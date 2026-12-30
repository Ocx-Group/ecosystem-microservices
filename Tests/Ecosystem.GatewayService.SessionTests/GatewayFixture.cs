using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Asp.Versioning;
using Ecosystem.AccountService.Api;
using Ecosystem.AccountService.Application.Services;
using Ecosystem.Domain.Core.MultiTenancy;
using Ecosystem.Infra.IoC.MultiTenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Ecosystem.GatewayService.SessionTests;

/// <summary>
/// Runs the real gateway on Kestrel in front of the real controllers of each service.
/// Only the body of the actions is replaced: a filter answers "reached:Controller.Action"
/// before model binding, so no database, broker or payment provider is ever touched.
/// </summary>
public class GatewayFixture : IAsyncLifetime
{
    public const string ReachedPrefix = "reached:";

    /// <summary>Response header with the brand the service was told the session belongs to.</summary>
    public const string SeenBrandHeader = "X-Seen-Session-Brand";

    /// <summary>Response headers with the account the service was told the session belongs to.</summary>
    public const string SeenAccountHeader = "X-Seen-Session-Account";
    public const string ObservedAccountHeader = "X-Seen-Session-Account-Observed";
    public const string SeenPanelUserHeader = "X-Seen-Session-Panel-User";

    protected virtual bool EnforcesSession => true;

    /// <summary>When on, the request is read as in production and the filters of each action run too.</summary>
    protected virtual bool ReadsRequest => false;

    /// <summary>Requests allowed in ten seconds. So many that only the tests about them notice.</summary>
    protected virtual string[] RateLimits =>
        ["--RateLimiting:PermitLimit=1000000", "--RateLimiting:LoginPermitLimit=1000000"];

    /// <summary>How long the gateway trusts what it knows of a session. Unset, as in production.</summary>
    protected virtual string[] SessionSettings => [];

    /// <summary>What the account service answers about the sessions. Unless a test says so, all are open.</summary>
    internal SessionBook Sessions { get; } = new();

    private static readonly (string Cluster, string Assembly)[] Services =
    [
        ("account-cluster", "Ecosystem.AccountService.Api"),
        ("configuration-cluster", "Ecosystem.ConfigurationService.Api"),
        ("inventory-cluster", "Ecosystem.InventoryService.Api"),
        ("notification-cluster", "Ecosystem.NotificationService.Api"),
        ("wallet-cluster", "Ecosystem.WalletService.Api"),
    ];

    private static readonly string GatewayDirectory =
        Path.Combine(FindRepositoryRoot(), "Microservices", "GatewayService", "Api");

    /// <summary>Each service would watch its settings for changes, and the system only allows so many.</summary>
    private const string WithoutWatchingSettings = "--hostBuilder:reloadConfigOnChange=false";

    private readonly List<WebApplication> _services = [];

    public HttpClient Client { get; } = new();
    public Uri GatewayAddress { get; private set; } = null!;
    public string GatewaySettingsPath { get; } = Path.Combine(GatewayDirectory, "appsettings.json");

    public async Task InitializeAsync()
    {
        List<string> args =
        [
            $"--contentRoot={GatewayDirectory}",
            "--environment=Production",
            WithoutWatchingSettings,
            "--Logging:LogLevel:Default=Error",
            "--Logging:LogLevel:Yarp=Error",
            $"--SessionProtection:Enforce={EnforcesSession}",
            $"--Jwt:Key={SessionTokens.Key}",
            $"--Jwt:Issuer={SessionTokens.Issuer}",
            $"--Jwt:Audience={SessionTokens.Issuer}",
            .. RateLimits,
            .. SessionSettings,
        ];

        foreach (var (cluster, assembly) in Services)
        {
            var address = await StartServiceAsync(Assembly.Load(assembly));
            args.Add($"--ReverseProxy:Clusters:{cluster}:Destinations:default:Address={address}");
        }

        var entryPoint = Assembly.Load("Ecosystem.GatewayService.Api").EntryPoint!;
        for (var attempt = 1; Client.BaseAddress is null; attempt++)
        {
            GatewayAddress = new Uri($"http://127.0.0.1:{GetFreePort()}");
            string[] all = [.. args, $"--urls={GatewayAddress}"];
            try
            {
                await WaitUntilHealthyAsync(Task.Run(() => entryPoint.Invoke(null, [all])));
                Client.BaseAddress = GatewayAddress;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is IOException && attempt < 5)
            {
                // Another server of the tests, which run at the same time, has just taken that port.
            }
        }
    }

    public async Task DisposeAsync()
    {
        Client.Dispose();
        foreach (var service in _services)
            await service.DisposeAsync();
    }

    /// <summary>Writes the request line untouched: HttpClient would normalize the path first.</summary>
    public async Task<string> SendRawAsync(string method, string target, string? sessionToken = null)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, GatewayAddress.Port);
        await using var stream = tcp.GetStream();
        var session = sessionToken is null ? "" : $"X-Session-Token: {sessionToken}\r\n";
        var request = $"{method} {target} HTTP/1.1\r\nHost: {GatewayAddress.Authority}\r\n{session}" +
                      "Content-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    private async Task<string> StartServiceAsync(Assembly api)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = Directory.CreateTempSubdirectory("gateway-tests-").FullName,
            Args = [WithoutWatchingSettings],
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var controllers = builder.Services
            .AddControllers(options => options.Filters.Add(ReadsRequest ? new AnswerAfterReading() : new AnswerWithActionName()))
            .ConfigureApplicationPartManager(parts => parts.ApplicationParts.Clear())
            .AddApplicationPart(api);
        if (api.GetName().Name == "Ecosystem.AccountService.Api") controllers.AddNewtonsoftJson();
        builder.Services.AddSingleton<IControllerActivator, WithoutDependencies>();
        builder.Services.AddSingleton<ISessionStates>(Sessions);
        builder.Services.AddSingleton<IAuthorizationPolicyProvider, EveryoneAllowed>();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ISessionAccount, HttpContextSessionAccount>();
        builder.Services.AddApiVersioning(options =>
        {
            options.DefaultApiVersion = new ApiVersion(1, 0);
            options.AssumeDefaultVersionWhenUnspecified = true;
        }).AddMvc();

        var service = builder.Build();
        service.UseWebSockets();
        service.MapControllers();
        // The real address, so the gateway and the service cannot stop understanding each other.
        if (api.GetName().Name == "Ecosystem.AccountService.Api") service.MapSessionStates();
        service.Map("/hubs/{**path}", context =>
        {
            if (context.WebSockets.IsWebSocketRequest) return EchoAsync(context);
            Describe(context);
            return context.Response.WriteAsync(ReachedPrefix + context.Request.QueryString);
        });
        await service.StartAsync();
        _services.Add(service);
        return service.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    }

    /// <summary>Method and path, as the gateway publishes it, of every action without [Authorize].</summary>
    public IEnumerable<(string Method, string Path)> UnauthorizedActions()
    {
        foreach (var service in _services)
        foreach (var endpoint in service.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            if (endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is not { } action
                || (endpoint.Metadata.GetMetadata<IAuthorizeData>() is not null
                    && endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null))
                continue;

            var path = "/" + Regex.Replace(endpoint.RoutePattern.RawText!, @"\{version[^}]*\}", "1");
            path = Regex.Replace(path, @"\{[^}]*\}", "5");
            if (action.ControllerName == "Storage")
                path = path.Replace("/Storage/", service == _services[0] ? "/account-storage/" : "/inventory-storage/");
            yield return (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods[0], path);
        }
    }

    private async Task WaitUntilHealthyAsync(Task gateway)
    {
        using var client = new HttpClient();
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (gateway.IsFaulted) await gateway;
            try
            {
                if ((await client.GetAsync(new Uri(GatewayAddress, "/health"))).IsSuccessStatusCode) return;
            }
            catch (HttpRequestException)
            {
                // Not listening yet.
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("The gateway did not start.");
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    internal static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "EcosystemMicroservices.slnx")))
                return dir.FullName;
        throw new DirectoryNotFoundException("EcosystemMicroservices.slnx not found.");
    }

    private static async Task EchoAsync(HttpContext context)
    {
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var buffer = new byte[100];
        try
        {
            while (await socket.ReceiveAsync(buffer, context.RequestAborted) is { MessageType: not WebSocketMessageType.Close } message)
                await socket.SendAsync(buffer.AsMemory(0, message.Count), message.MessageType, true, context.RequestAborted);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // Cut off by the gateway.
        }
    }

    private static void Describe(HttpContext context)
    {
        var (seen, sent) = (context.Response.Headers, context.Request.Headers);
        seen[SeenBrandHeader] = sent["X-Session-Brand"].ToString();
        seen[SeenAccountHeader] = sent["X-Session-Account"].ToString();
        seen[ObservedAccountHeader] = sent["X-Session-Account-Observed"].ToString();
        seen[SeenPanelUserHeader] = sent["X-Session-Panel-User"].ToString();
    }

    private static ContentResult Answer(FilterContext context)
    {
        Describe(context.HttpContext);
        var action = (ControllerActionDescriptor)context.ActionDescriptor;
        return new ContentResult { Content = $"{ReachedPrefix}{action.ControllerName}.{action.ActionName}" };
    }

    private sealed class AnswerWithActionName : IAuthorizationFilter
    {
        public void OnAuthorization(AuthorizationFilterContext context) => context.Result = Answer(context);
    }

    /// <summary>Takes the place of the action itself, after every other filter.</summary>
    private sealed class AnswerAfterReading : IActionFilter, IOrderedFilter
    {
        public int Order => int.MaxValue;
        public void OnActionExecuting(ActionExecutingContext context) => context.Result = Answer(context);
        public void OnActionExecuted(ActionExecutedContext context) { }
    }

    /// <summary>What each service asks for on its own is not looked at here, only what the gateway lets through.</summary>
    private sealed class EveryoneAllowed : IAuthorizationPolicyProvider
    {
        private static readonly AuthorizationPolicy Policy =
            new AuthorizationPolicyBuilder().RequireAssertion(_ => true).Build();

        public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName) => Task.FromResult<AuthorizationPolicy?>(Policy);
        public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => Task.FromResult(Policy);
        public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => Task.FromResult<AuthorizationPolicy?>(null);
    }

    /// <summary>The actions never run, so their controllers need nothing.</summary>
    private sealed class WithoutDependencies : IControllerActivator
    {
        public object Create(ControllerContext context)
            => RuntimeHelpers.GetUninitializedObject(context.ActionDescriptor.ControllerTypeInfo);
        public void Release(ControllerContext context, object controller) { }
    }
}

/// <summary>The gateway as it runs while the webs are being updated: it reports, but lets through.</summary>
public class ObservingGatewayFixture : GatewayFixture
{
    protected override bool EnforcesSession => false;
}

/// <summary>Also reads the requests, to see what the services do with the account they name.</summary>
public sealed class ReadingGatewayFixture : GatewayFixture
{
    protected override bool ReadsRequest => true;
}

public sealed class ObservingReadingGatewayFixture : ObservingGatewayFixture
{
    protected override bool ReadsRequest => true;
}

/// <summary>Few requests and a window that does not end during the tests, so each one can be counted.</summary>
public sealed class LimitedGatewayFixture : GatewayFixture
{
    public const int PermitLimit = 20;
    public const int LoginPermitLimit = 5;

    protected override string[] RateLimits =>
    [
        $"--RateLimiting:PermitLimit={PermitLimit}", $"--RateLimiting:LoginPermitLimit={LoginPermitLimit}",
        "--RateLimiting:WindowSeconds=600", "--RateLimiting:QueueLimit=0",
    ];
}

/// <summary>Looks at the sessions again every second instead of every half minute.</summary>
public sealed class ClosingGatewayFixture : GatewayFixture
{
    public static readonly TimeSpan Recheck = TimeSpan.FromSeconds(1);

    protected override string[] SessionSettings => [$"--SessionProtection:RecheckSeconds={Recheck.TotalSeconds}"];
}

/// <summary>Takes the place of the stored passwords.</summary>
internal sealed class SessionBook : ISessionStates
{
    private readonly ConcurrentDictionary<string, SessionState> _states = new();
    private readonly ConcurrentDictionary<string, int> _asked = new();

    /// <summary>The service answers with an error, or not at all.</summary>
    public volatile bool Fails;
    public volatile bool Hangs;

    public void Set(string tokenType, long account, string? stamp, bool acceptsUnstamped = false, string? role = null)
        => _states[$"{tokenType}:{account}"] = new SessionState(stamp, acceptsUnstamped, role);

    public int TimesAsked(string tokenType, long account) => _asked.GetValueOrDefault($"{tokenType}:{account}");

    public async Task<SessionState?> FindAsync(string tokenType, long accountId, long brandId)
    {
        _asked.AddOrUpdate($"{tokenType}:{accountId}", 1, (_, times) => times + 1);
        if (Hangs) await Task.Delay(TimeSpan.FromSeconds(20));
        if (Fails) throw new InvalidOperationException("No database.");
        return _states.GetValueOrDefault($"{tokenType}:{accountId}") ?? new SessionState("unknown", true);
    }

    public Task PasswordChangedAsync(string tokenType, long accountId) => throw new NotSupportedException();
}
