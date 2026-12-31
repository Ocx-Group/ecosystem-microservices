using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using Asp.Versioning;
using Ecosystem.AccountService.Api;
using Ecosystem.AccountService.Api.Controllers;
using Ecosystem.AccountService.Api.Hubs;
using Ecosystem.AccountService.Api.Mappings;
using Ecosystem.AccountService.Application.Adapters;
using Ecosystem.AccountService.Application.Services;
using Ecosystem.AccountService.Domain.Enums;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.AccountService.Domain.Models;
using Ecosystem.AccountService.Infra.IoC;
using Ecosystem.Domain.Core.Bus;
using Ecosystem.Domain.Core.Caching;
using Ecosystem.Domain.Core.Events;
using Ecosystem.Infra.IoC.MultiTenancy;
using Google.Apis.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Ecosystem.AccountService.AuthenticationTests;

/// <summary>
/// The account service over HTTP with its own dependency registration. Only the database, the
/// outgoing mail and the clock are replaced, so these tests see what a caller would see.
/// </summary>
public sealed class AccountApi : IAsyncLifetime
{
    public const int BrandId = 7;
    public const string Password = "Maria#2026";
    public const string NewPassword = "Maria#2027-nueva";

    private WebApplication _service = null!;

    /// <summary>Where the network in front of the service leaves the address of the caller, if it does.</summary>
    public string? CallerAddressHeader { get; init; } = "X-Real-IP";

    /// <summary>Set it to run several copies of the service that count together.</summary>
    public IAttemptCounter? Counter { get; init; }

    public HttpClient Client { get; } = new();
    public Clock Clock { get; } = new();
    public List<SendEmailEvent> Emails { get; } = [];
    public List<AffiliatesBtc> WithdrawalAddresses { get; } = [];
    public Table<UsersAffiliate> Affiliates { get; } = new();
    public Table<User> Users { get; } = new();
    public Table<Role> Roles { get; } = new();
    public List<Privilege> Privileges { get; } = [];
    public List<LoginMovement> Logins { get; } = [];

    /// <summary>Opens every affiliate of the brand. There is none unless a test sets it.</summary>
    public string? MasterPassword { get; set; }

    /// <summary>The next mail cannot be handed over.</summary>
    public bool MailFails { get; set; }
    public List<Ticket> Tickets { get; } = [];
    public List<TicketMessage> TicketMessages { get; } = [];

    public UsersAffiliate Maria => Affiliates.Rows.Single(row => row.Id == 9);

    public async Task InitializeAsync()
    {
        Affiliates.Rows.Add(NewAffiliate(9, "maria", Password));
        Affiliates.Rows.Add(NewAffiliate(10, "pedro", "Pedro#2026"));
        Users.Rows.Add(new User
        {
            Id = 1, Username = "admin", Email = "admin@example.com", BrandId = BrandId, Status = true,
            Password = Hash("Admin#2026"), Rol = new Role { Name = "Administrador" },
        });

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Production,
            ContentRootPath = Directory.CreateTempSubdirectory("account-tests-").FullName,
            // The system only allows so many watches, and each test starts a service.
            Args = ["--hostBuilder:reloadConfigOnChange=false"],
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Key"] = "unit-test-signing-key-with-at-least-32-bytes",
            ["Jwt:Issuer"] = "Ecosystem.Tests",
            ["Jwt:Audience"] = "Ecosystem.Tests",
            ["ConnectionStrings:PostgreSqlConnection"] = "Host=127.0.0.1;Port=1",
            ["CallerAddressHeader"] = CallerAddressHeader,
        });
        builder.Services.AddControllers().AddNewtonsoftJson().AddApplicationPart(typeof(AuthController).Assembly);
        builder.Services.AddApiVersioning(options =>
        {
            options.DefaultApiVersion = new ApiVersion(1, 0);
            options.AssumeDefaultVersionWhenUnspecified = true;
        }).AddMvc();
        builder.Services.AddSignalR(options => options.EnableDetailedErrors = true);
        builder.Services.AddAccountServiceDependencies(
            builder.Configuration, "rabbitmq://127.0.0.1", "none", "none", typeof(GrpcMappingProfile).Assembly);

        // Nothing here may try to reach a broker.
        foreach (var hosted in builder.Services
                     .Where(service => service.ServiceType == typeof(IHostedService)
                                       && $"{service.ImplementationType}{service.ImplementationFactory?.Method.DeclaringType}"
                                           .Contains("MassTransit")).ToList())
            builder.Services.Remove(hosted);

        builder.Services.AddSingleton<TimeProvider>(Clock);
        if (Counter is not null) builder.Services.AddSingleton(Counter);
        Replace<IUserAffiliateInfoRepository>(builder.Services, AnswerAffiliates);
        Replace<IUserRepository>(builder.Services, AnswerUsers);
        Replace<IRoleRepository>(builder.Services, AnswerRoles);
        Replace<IPrivilegeRepository>(builder.Services, AnswerPrivileges);
        Replace<IMasterPasswordRepository>(builder.Services, (_, _) => Task.FromResult(MasterPassword is null
            ? null
            : new MasterPassword { BrandId = BrandId, Password = Hash(MasterPassword) }));
        Replace<ILoginMovementsRepository>(builder.Services, AnswerLogins);
        Replace<IAffiliateBtcRepository>(builder.Services, (_, args) =>
        {
            WithdrawalAddresses.Add((AffiliatesBtc)args[0]!);
            return Task.FromResult((AffiliatesBtc)args[0]!);
        });
        Replace<ITicketRepository>(builder.Services, AnswerTickets);
        Replace<ITicketMessageRepository>(builder.Services, AnswerTicketMessages);
        Replace<IBlockchainService>(builder.Services, (_, _) => Task.FromResult(true));
        Replace<IGoogleTokenValidator>(builder.Services, (_, args) => Task.FromResult<GoogleJsonWebSignature.Payload?>(
            new GoogleJsonWebSignature.Payload
            {
                Email = (string)args[0]!, EmailVerified = true, Subject = $"subject-of-{args[0]}", GivenName = "Nombre",
            }));
        Replace<IConfigurationServiceAdapter>(builder.Services, (method, _) =>
            typeof(Task).GetMethod(nameof(Task.FromResult))!
                .MakeGenericMethod(method.ReturnType.GenericTypeArguments[0])
                .Invoke(null, [Activator.CreateInstance(method.ReturnType.GenericTypeArguments[0])])!);
        Replace<IEventBus>(builder.Services, (_, args) =>
        {
            if (MailFails) return Task.FromException(new InvalidOperationException("No broker."));
            if (args[0] is SendEmailEvent email) Emails.Add(email);
            return Task.CompletedTask;
        });

        _service = builder.Build();
        // Like TenantResolutionMiddleware, which leaves the hubs out.
        _service.Use((context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/hubs")) context.Items["tenantId"] = (long)BrandId;
            return next(context);
        });
        // The gateway asks here without the key of the service.
        _service.UseWhen(context => context.Request.Path.StartsWithSegments("/internal"), app => app.UseTenantResolution());
        _service.MapControllers();
        _service.MapSessionStates();
        _service.MapHub<TicketHubService>("/hubs/tickets");
        await _service.StartAsync();
        Client.BaseAddress = new Uri(_service.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single());
    }

    public async Task DisposeAsync()
    {
        Client.Dispose();
        await _service.DisposeAsync();
    }

    /// <summary>Sends the request as the webs do and returns the answer they would read.</summary>
    public async Task<JObject> SendAsync(
        string method, string path, object? body = null, string? sessionToken = null, string? address = null,
        int? panelUser = null)
    {
        var (status, answer) = await TrySendAsync(method, path, body, sessionToken, address, panelUser);
        Assert.True(status is >= 200 and < 300, $"{method} {path}: {status} {answer}");
        return answer;
    }

    /// <summary>The same, for what may be refused.</summary>
    public async Task<(int Status, JObject Answer)> TrySendAsync(
        string method, string path, object? body = null, string? sessionToken = null, string? address = null,
        int? panelUser = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/v1/" + path);
        if (body is not null)
            request.Content = new StringContent(
                JsonConvert.SerializeObject(body), Encoding.UTF8, new MediaTypeHeaderValue("application/json"));
        if (sessionToken is not null) request.Headers.Add("X-Session-Token", sessionToken);
        if (address is not null) request.Headers.Add("X-Real-IP", address);
        // Whoever the gateway says that has the session.
        if (panelUser is not null) request.Headers.Add("X-Session-Panel-User", panelUser.ToString());
        using var response = await Client.SendAsync(request);
        return ((int)response.StatusCode, JObject.Parse(await response.Content.ReadAsStringAsync()));
    }

    /// <param name="address">What the network says.</param>
    /// <param name="ipAddress">What the page says, which is what is kept with each login.</param>
    public Task<JObject> LoginAsync(string userName, string password, string? address = null, string? ipAddress = null)
        => SendAsync("POST", "auth/login", new { userName, password, ipAddress }, address: address);

    /// <summary>With the Google account of that mailbox.</summary>
    public Task<JObject> GoogleLoginAsync(string email, object? signUp = null)
    {
        var request = JObject.FromObject(signUp ?? new { });
        request["idToken"] = email;
        return SendAsync("POST", "auth/google", request);
    }

    public string SessionOf(UsersAffiliate affiliate)
        => _service.Services.GetRequiredService<IAffiliateAccessTokenIssuer>().Issue(affiliate);

    public string AdminSession()
        => _service.Services.GetRequiredService<IAdminAccessTokenIssuer>().Issue(Users.Rows.Single());

    /// <summary>The code in the last mail of that kind.</summary>
    public string MailedCode(string template)
        => Emails.Last(email => email.TemplateKey == template).Placeholders["verificationCode"];

    public static UsersAffiliate NewAffiliate(int id, string userName, string password) => new()
    {
        Id = id, Username = userName, Email = $"{userName}@example.com", BrandId = BrandId, Status = 1,
        Password = Hash(password), Name = "Nombre", LastName = "Apellido", Phone = "555", Identification = "ID-77",
        Address = "Calle 1", Sponsor = 3, SecurityPin = "pin-4321", SecretQuestion = "secret-question",
        SecretAnswer = "secret-answer", GoogleAuthCode = $"google-{id}", ActivationDate = new DateTime(2026, 1, 2),
        EmailVerification = true, StatusActivation = "Aprobación_Pendiente",
        CountryNavigation = new Country { Id = 1, Name = "Panamá" },
    };

    /// <summary>Lowest cost of the algorithm: the tests check it hundreds of times.</summary>
    private static string Hash(string password) => BCrypt.Net.BCrypt.HashPassword(password, 4);

    private object AnswerAffiliates(MethodInfo method, object?[] args)
    {
        switch (method.Name)
        {
            case nameof(IUserAffiliateInfoRepository.GetAffiliateByIdAsync):
                return Affiliates.Find(row => row.Id == (long)args[0]! && row.BrandId == (long)args[1]!);
            case nameof(IUserAffiliateInfoRepository.FindAffiliateByIdAsync):
                return Affiliates.Find(row => row.Id == (int)args[0]!);
            case nameof(IUserAffiliateInfoRepository.GetAffiliateByEmailAsync):
                return Affiliates.Find(row => row.Email == (string)args[0]!);
            case nameof(IUserAffiliateInfoRepository.GetAffiliateByGoogleAuthCodeAsync):
                return Affiliates.Find(row => row.Status == 1 && row.GoogleAuthCode == (string)args[0]!);
            case nameof(IUserAffiliateInfoRepository.CreateAffiliateAsync):
                var created = (UsersAffiliate)args[0]!;
                created.Id = Affiliates.Rows.Max(row => row.Id) + 1;
                Affiliates.Add(created);
                return Task.FromResult(created);
            case nameof(IUserAffiliateInfoRepository.GetAffiliateByUserNameAsync):
                return Affiliates.Find(row => row.Username.Equals((string)args[0]!, StringComparison.OrdinalIgnoreCase));
            case nameof(IUserAffiliateInfoRepository.GetAffiliateByUserNameAuthAsync):
                return Affiliates.Find(row =>
                    row.Status == 1 && row.Username.Equals((string)args[0]!, StringComparison.OrdinalIgnoreCase));
            case nameof(IUserAffiliateInfoRepository.GetAffiliatesAsync):
                return Task.FromResult(Affiliates.Rows.ToList());
            case nameof(IUserAffiliateInfoRepository.GetAffiliatesByIds):
                return Task.FromResult(Affiliates.Rows.Where(row => ((long[])args[0]!).Contains(row.Id)).ToList());
            case nameof(IUserAffiliateInfoRepository.CheckAffiliateExistenceAsync):
                var (email, userName) = ((string)args[0]!, (string)args[1]!);
                var emailExists = email != "" && Affiliates.Rows.Any(row => row.Email.Equals(email, StringComparison.OrdinalIgnoreCase));
                var nameExists = userName != "" && Affiliates.Rows.Any(row => row.Username.Equals(userName, StringComparison.OrdinalIgnoreCase));
                return Task.FromResult((emailExists, nameExists) switch
                {
                    (true, true) => ExistenceStatus.BothExist,
                    (true, false) => ExistenceStatus.EmailExists,
                    (false, true) => ExistenceStatus.UserNameExists,
                    _ => ExistenceStatus.None,
                });
            case nameof(IUserAffiliateInfoRepository.UpdateAffiliateAsync):
                var saved = (UsersAffiliate)args[0]!;
                saved.UpdatedAt = Clock.GetLocalNow().DateTime;
                Affiliates.Save(saved, row => row.Id == saved.Id);
                return Task.FromResult(saved);
            // Like the real one, it writes nothing but these columns.
            case nameof(IUserAffiliateInfoRepository.UpdateVerificationCodeAffiliateAsync):
                var changed = (UsersAffiliate)args[0]!;
                var stored = Affiliates.Rows.Single(row => row.Id == changed.Id);
                (stored.VerificationCode, stored.Attempts) = (changed.VerificationCode, changed.Attempts);
                stored.UpdatedAt = Clock.GetLocalNow().DateTime;
                return Task.FromResult(changed);
            default:
                throw new NotSupportedException(method.Name);
        }
    }

    private object AnswerTickets(MethodInfo method, object?[] args)
    {
        switch (method.Name)
        {
            case nameof(ITicketRepository.CreateTicket):
                var created = (Ticket)args[0]!;
                (created.Id, created.BrandId) = (Tickets.Count + 1, (long)args[1]!);
                Tickets.Add(created);
                return Task.FromResult(created);
            case nameof(ITicketRepository.FindTicket) or nameof(ITicketRepository.GetTicketById):
                return Task.FromResult(Tickets.SingleOrDefault(ticket => ticket.Id == (int)args[0]!));
            case nameof(ITicketRepository.GetAllTicketsByAffiliateId):
                return Task.FromResult(Tickets
                    .Where(ticket => ticket.AffiliateId == (int)args[0]! && ticket.BrandId == (long)args[1]!).ToList());
            case nameof(ITicketRepository.GetAllTickets) or nameof(ITicketRepository.GetTicketsByBrandId):
                return Task.FromResult(Tickets.Where(ticket => ticket.BrandId == (int)args[0]!).ToList());
            case nameof(ITicketRepository.DeleteTickets):
                var deleted = (List<Ticket>)args[0]!;
                Tickets.RemoveAll(deleted.Contains);
                return Task.FromResult(deleted);
            case nameof(ITicketRepository.GetImagesByTicketId) or nameof(ITicketRepository.DeleteImages):
                return Task.FromResult<List<TicketImage>?>([]);
            case nameof(ITicketRepository.GetMessagesByTicketId) or nameof(ITicketRepository.DeleteMessages):
                return Task.FromResult<List<TicketMessage>?>([]);
            default:
                throw new NotSupportedException(method.Name);
        }
    }

    private object AnswerTicketMessages(MethodInfo method, object?[] args)
    {
        switch (method.Name)
        {
            case nameof(ITicketMessageRepository.CreateTicketMessage):
                var message = (TicketMessage)args[0]!;
                TicketMessages.Add(message);
                return Task.FromResult(message);
            case nameof(ITicketMessageRepository.GetMessagesByTicketId):
                return Task.FromResult(TicketMessages.Where(row => row.TicketId == (long)args[0]!).ToList());
            case nameof(ITicketMessageRepository.UpdateMessagesByTicketId):
                var read = TicketMessages.Where(row => row.TicketId == (int)args[0]!).ToList();
                read.ForEach(row => row.IsRead = true);
                return Task.FromResult(read);
            default:
                throw new NotSupportedException(method.Name);
        }
    }

    private object AnswerUsers(MethodInfo method, object?[] args)
    {
        switch (method.Name)
        {
            case nameof(IUserRepository.GetUserByUserNameAsync):
                return Users.Find(row => row.Username == (string)args[0]!);
            case nameof(IUserRepository.GetUserByEmailAsync):
                return Users.Find(row => row.Email == (string)args[0]!);
            case nameof(IUserRepository.GetUserByIdAsync):
                return Users.Find(row => row.Id == (int)args[0]! && row.BrandId == (long)args[1]!);
            case nameof(IUserRepository.UpdateUserAsync):
                Users.Save((User)args[0]!, row => row.Id == ((User)args[0]!).Id);
                return Task.FromResult((User)args[0]!);
            case nameof(IUserRepository.CreateUserAsync):
                var created = (User)args[0]!;
                created.Id = Users.Rows.Max(row => row.Id) + 1;
                Users.Add(created);
                return Task.FromResult(created);
            case nameof(IUserRepository.DeleteUserAsync):
                return Task.FromResult(Users.Rows.RemoveAll(row => row.Id == ((User)args[0]!).Id) == 1);
            default:
                throw new NotSupportedException(method.Name);
        }
    }

    private object AnswerRoles(MethodInfo method, object?[] args)
    {
        switch (method.Name)
        {
            case nameof(IRoleRepository.GetRoleByIdAsync):
                return Roles.Find(row => row.Id == (int)args[0]!);
            case nameof(IRoleRepository.CreateRoleAsync):
                Roles.Add((Role)args[0]!);
                return Task.FromResult((Role)args[0]!);
            case nameof(IRoleRepository.UpdateRoleAsync):
                Roles.Save((Role)args[0]!, row => row.Id == ((Role)args[0]!).Id);
                return Task.FromResult((Role)args[0]!);
            case nameof(IRoleRepository.DeleteRoleAsync):
                return Task.FromResult(Roles.Rows.RemoveAll(row => row.Id == ((Role)args[0]!).Id) == 1);
            default:
                throw new NotSupportedException(method.Name);
        }
    }

    private object AnswerPrivileges(MethodInfo method, object?[] args)
    {
        switch (method.Name)
        {
            case nameof(IPrivilegeRepository.GetPrivilegeByIdAsync):
                return Task.FromResult(Privileges.SingleOrDefault(row => row.Id == (int)args[0]!));
            case nameof(IPrivilegeRepository.CreatePrivilegeAsync):
                Privileges.Add((Privilege)args[0]!);
                return Task.FromResult((Privilege)args[0]!);
            case nameof(IPrivilegeRepository.UpdatePrivilegeAsync):
                return Task.FromResult((Privilege)args[0]!);
            default:
                throw new NotSupportedException(method.Name);
        }
    }

    private object AnswerLogins(MethodInfo method, object?[] args)
    {
        switch (method.Name)
        {
            case nameof(ILoginMovementsRepository.CreateAsync):
                Logins.Add((LoginMovement)args[0]!);
                return Task.FromResult((LoginMovement)args[0]!);
            case "HasLoggedInFromAsync":
                return Task.FromResult(Logins.Any(row =>
                    (row.AffiliateId, row.BrandId, row.IpAddress) == ((long)args[0]!, (long)args[1]!, (string)args[2]!)));
            default:
                throw new NotSupportedException(method.Name);
        }
    }

    private static void Replace<T>(IServiceCollection services, Func<MethodInfo, object?[], object> answer)
        where T : class
    {
        var proxy = DispatchProxy.Create<T, Answering>();
        ((Answering)(object)proxy).Answer = answer;
        services.AddSingleton(proxy);
    }

    public class Answering : DispatchProxy
    {
        public Func<MethodInfo, object?[], object> Answer { get; set; } = null!;
        protected override object Invoke(MethodInfo? method, object?[]? args) => Answer(method!, args ?? []);
    }

    /// <summary>Hands out copies, so a change that is not saved does not count.</summary>
    public sealed class Table<T> where T : class
    {
        private static readonly MethodInfo Clone =
            typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;

        public List<T> Rows { get; } = [];

        public Task<T?> Find(Func<T, bool> matches)
            => Task.FromResult(Rows.FirstOrDefault(matches) is { } row ? (T?)Clone.Invoke(row, null) : null);

        public void Add(T row) => Rows.Add((T)Clone.Invoke(row, null)!);

        public void Save(T changed, Predicate<T> matches)
            => Rows[Rows.FindIndex(matches)] = (T)Clone.Invoke(changed, null)!;
    }
}

public sealed class Clock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    public void Advance(TimeSpan time) => _now += time;
}
