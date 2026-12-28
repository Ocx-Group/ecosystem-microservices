using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Asp.Versioning;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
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

    protected virtual bool EnforcesSession => true;

    private static readonly (string Cluster, string Assembly)[] Services =
    [
        ("account-cluster", "Ecosystem.AccountService.Api"),
        ("inventory-cluster", "Ecosystem.InventoryService.Api"),
        ("notification-cluster", "Ecosystem.NotificationService.Api"),
        ("wallet-cluster", "Ecosystem.WalletService.Api"),
    ];

    private static readonly string GatewayDirectory =
        Path.Combine(FindRepositoryRoot(), "Microservices", "GatewayService", "Api");

    private readonly List<WebApplication> _services = [];

    public HttpClient Client { get; } = new();
    public Uri GatewayAddress { get; private set; } = null!;
    public string GatewaySettingsPath { get; } = Path.Combine(GatewayDirectory, "appsettings.json");

    public async Task InitializeAsync()
    {
        var port = GetFreePort();
        GatewayAddress = new Uri($"http://127.0.0.1:{port}");
        Client.BaseAddress = GatewayAddress;

        List<string> args =
        [
            $"--urls={GatewayAddress}",
            $"--contentRoot={GatewayDirectory}",
            "--environment=Production",
            "--RateLimiting:PermitLimit=1000000",
            "--Logging:LogLevel:Default=Error",
            "--Logging:LogLevel:Yarp=Error",
            $"--SessionProtection:Enforce={EnforcesSession}",
            $"--Jwt:Key={SessionTokens.Key}",
            $"--Jwt:Issuer={SessionTokens.Issuer}",
            $"--Jwt:Audience={SessionTokens.Issuer}",
        ];

        foreach (var (cluster, assembly) in Services)
        {
            var address = await StartServiceAsync(Assembly.Load(assembly));
            args.Add($"--ReverseProxy:Clusters:{cluster}:Destinations:default:Address={address}");
        }

        var entryPoint = Assembly.Load("Ecosystem.GatewayService.Api").EntryPoint!;
        var gateway = Task.Run(() => entryPoint.Invoke(null, [args.ToArray()]));
        await WaitUntilHealthyAsync(gateway);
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
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services
            .AddControllers(options => options.Filters.Add(new AnswerWithActionName()))
            .ConfigureApplicationPartManager(parts => parts.ApplicationParts.Clear())
            .AddApplicationPart(api);
        builder.Services.AddApiVersioning(options =>
        {
            options.DefaultApiVersion = new ApiVersion(1, 0);
            options.AssumeDefaultVersionWhenUnspecified = true;
        }).AddMvc();

        var service = builder.Build();
        service.MapControllers();
        await service.StartAsync();
        _services.Add(service);
        return service.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    }

    private async Task WaitUntilHealthyAsync(Task gateway)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (gateway.IsFaulted) await gateway;
            try
            {
                if ((await Client.GetAsync("/health")).IsSuccessStatusCode) return;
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

    private sealed class AnswerWithActionName : IAuthorizationFilter
    {
        public void OnAuthorization(AuthorizationFilterContext context)
        {
            var action = (ControllerActionDescriptor)context.ActionDescriptor;
            context.HttpContext.Response.Headers[SeenBrandHeader] =
                context.HttpContext.Request.Headers["X-Session-Brand"];
            context.Result = new ContentResult
            {
                Content = $"{ReachedPrefix}{action.ControllerName}.{action.ActionName}",
            };
        }
    }
}

/// <summary>The gateway as it runs while the webs are being updated: it reports, but lets through.</summary>
public sealed class ObservingGatewayFixture : GatewayFixture
{
    protected override bool EnforcesSession => false;
}
