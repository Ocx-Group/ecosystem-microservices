using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Transforms;

namespace Ecosystem.GatewayService.Api.Security;

/// <summary>
/// Requires a valid login for the sensitive routes. The webs send the token they receive at login in
/// <see cref="HeaderName"/>, because Authorization already carries the key of each service.
/// </summary>
/// <remarks>
/// Each entry becomes a proxy route of its own, more specific than the "{**catch-all}" it derives from,
/// so the router itself decides what matches (casing, trailing slash, escaping) and other verbs on the
/// same path are not affected.
/// </remarks>
public static class SessionProtection
{
    public const string HeaderName = "X-Session-Token";

    /// <summary>Brand of the validated session. The services check it against X-Client-ID.</summary>
    public const string BrandHeaderName = "X-Session-Brand";

    private const string Scheme = "Session";
    private const string AdminPolicy = "admin-session";
    private const string AnyUserPolicy = "user-session";
    private const string CatchAll = "{**catch-all}";

    private static readonly (string Method, string Path, string Policy)[] Routes =
    [
        // Payments and balance.
        ("POST", "/api/{version}/coinPay/sendFunds", AdminPolicy),
        ("POST", "/api/{version}/conPayments/createMassWithdrawal", AdminPolicy),
        ("POST", "/api/{version}/wallet/createCreditAdmin", AdminPolicy),
        ("POST", "/api/{version}/wallet/payWithMyBalanceAdmin", AdminPolicy),
        ("POST", "/api/{version}/wallet/rejectOrCancelRevertDebitTransaction", AdminPolicy),
        ("DELETE", "/api/{version}/wallet/{id}", AdminPolicy),
        ("POST", "/api/{version}/walletModel1A/createServiceBalanceAdmin", AdminPolicy),
        ("POST", "/api/{version}/walletModel1B/createServiceBalanceAdmin", AdminPolicy),
        ("POST", "/api/{version}/walletRequest/processOption", AdminPolicy),
        ("POST", "/api/{version}/walletRequest/administrativePaymentAsync", AdminPolicy),
        ("POST", "/api/{version}/paymentTransaction/confirmPayment", AdminPolicy),
        ("POST", "/api/{version}/invoice/processAndReturnBalancesForModels1A1B2", AdminPolicy),
        ("POST", "/api/{version}/invoice/handleDebitTransaction", AdminPolicy),

        // File storage. Affiliates only upload through the account service, which keeps each one
        // inside their own folders.
        ("POST", "/api/{version}/account-storage/upload", AnyUserPolicy),
        ("POST", "/api/{version}/inventory-storage/upload", AdminPolicy),
        ("POST", "/api/{version}/storage/upload", AdminPolicy),

        // Users, roles and privileges.
        ("POST", "/api/{version}/user", AdminPolicy),
        ("PUT", "/api/{version}/user/{id}", AdminPolicy),
        ("DELETE", "/api/{version}/user/{id}", AdminPolicy),
        ("POST", "/api/{version}/role", AdminPolicy),
        ("PUT", "/api/{version}/role/{id}", AdminPolicy),
        ("DELETE", "/api/{version}/role/{id}", AdminPolicy),
        ("POST", "/api/{version}/privilege", AdminPolicy),
        ("PUT", "/api/{version}/privilege/{id}", AdminPolicy),

        // Outgoing mail and its templates.
        ("POST", "/api/{version}/email/send", AdminPolicy),
        ("POST", "/api/{version}/template", AdminPolicy),
        ("PUT", "/api/{version}/template/{id}", AdminPolicy),
        ("DELETE", "/api/{version}/template/{id}", AdminPolicy),
        ("POST", "/api/{version}/invoice/sendInvitationsForUpcomingCourses", AdminPolicy),
    ];

    public static IReverseProxyBuilder AddSessionProtection(
        this IReverseProxyBuilder proxy, IConfiguration configuration, string jwtKey)
    {
        proxy.Services.AddAuthentication().AddJwtBearer(Scheme, options =>
        {
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = configuration["Jwt:Issuer"],
                ValidAudience = configuration["Jwt:Audience"],
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            };
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    context.Token = context.Request.Headers[HeaderName].ToString();
                    // Otherwise the handler would go on to read Authorization.
                    if (context.Token.Length == 0) context.NoResult();
                    return Task.CompletedTask;
                },
                OnChallenge = context =>
                {
                    context.HandleResponse();
                    return RejectAsync(context.Response, StatusCodes.Status401Unauthorized,
                        "session_required", "Tu sesión ha caducado. Vuelve a iniciar sesión.");
                },
                OnForbidden = context => RejectAsync(context.Response, StatusCodes.Status403Forbidden,
                    "session_forbidden", "Tu cuenta no tiene permiso para esta operación."),
            };
        });

        proxy.Services.AddSingleton<IAuthorizationHandler, SessionHandler>();
        proxy.Services.AddAuthorizationBuilder()
            .AddPolicy(AdminPolicy, policy => policy
                .AddAuthenticationSchemes(Scheme)
                .AddRequirements(new SessionRequirement("admin")))
            .AddPolicy(AnyUserPolicy, policy => policy
                .AddAuthenticationSchemes(Scheme)
                .AddRequirements(new SessionRequirement("admin", "affiliate")));

        return proxy
            .LoadFromMemory(CreateRoutes(configuration), [])
            .AddTransforms(context =>
            {
                var isProtected = context.Route.AuthorizationPolicy is AdminPolicy or AnyUserPolicy;
                context.AddRequestTransform(transform =>
                {
                    transform.ProxyRequest.Headers.Remove(BrandHeaderName);
                    var brandId = transform.HttpContext.User.FindFirstValue("brand_id");
                    if (isProtected && IsEnforced(configuration) && brandId is not null)
                        transform.ProxyRequest.Headers.TryAddWithoutValidation(BrandHeaderName, brandId);
                    return ValueTask.CompletedTask;
                });
            });
    }

    /// <summary>When off, a missing session is only logged. Meant for the days the webs are being updated.</summary>
    private static bool IsEnforced(IConfiguration configuration)
        => configuration.GetValue("SessionProtection:Enforce", true);

    /// <summary>Copies cluster, headers, rate limit and destination from the route each entry narrows down.</summary>
    private static List<RouteConfig> CreateRoutes(IConfiguration configuration)
    {
        var configured = configuration.GetSection("ReverseProxy:Routes").GetChildren().ToList();
        var routes = new List<RouteConfig>();

        foreach (var (method, path, policy) in Routes)
        {
            var segments = path.Split('/');
            var parentPath = string.Join('/', segments.Take(4)) + "/" + CatchAll;
            var rest = string.Join('/', segments.Skip(4));
            var parents = configured
                .Where(route => parentPath.Equals(route["Match:Path"], StringComparison.OrdinalIgnoreCase))
                .ToList();

            // Better not to start than to leave the route unprotected without anyone noticing.
            if (parents.Count == 0)
                throw new InvalidOperationException($"No proxy route matches the protected path '{path}'.");

            routes.AddRange(parents.Select(parent => new RouteConfig
            {
                RouteId = $"{parent.Key}:{method}:{rest}",
                ClusterId = parent["ClusterId"],
                AuthorizationPolicy = policy,
                RateLimiterPolicy = parent["RateLimiterPolicy"],
                Match = new RouteMatch
                {
                    Path = path,
                    Methods = [method],
                    Headers = parent.GetSection("Match:Headers").Get<RouteHeader[]>(),
                },
                Transforms =
                [
                    new Dictionary<string, string>
                    {
                        ["PathPattern"] = parent["Transforms:0:PathPattern"]!.Replace(CatchAll, rest).TrimEnd('/'),
                    },
                ],
            }));
        }

        return routes;
    }

    private static Task RejectAsync(HttpResponse response, int status, string reason, string message)
    {
        response.StatusCode = status;
        return response.WriteAsJsonAsync(new { success = false, code = status, reason, message });
    }

    private sealed class SessionRequirement(params string[] tokenTypes) : IAuthorizationRequirement
    {
        public string[] TokenTypes { get; } = tokenTypes;
    }

    private sealed class SessionHandler(IConfiguration configuration, ILogger<SessionRequirement> logger)
        : AuthorizationHandler<SessionRequirement>
    {
        protected override Task HandleRequirementAsync(
            AuthorizationHandlerContext context, SessionRequirement requirement)
        {
            var tokenType = context.User.FindFirstValue("token_type");
            if (requirement.TokenTypes.Contains(tokenType))
            {
                context.Succeed(requirement);
                return Task.CompletedTask;
            }

            var request = (context.Resource as HttpContext)?.Request;
            logger.LogWarning(
                "[Gateway] Protected route without the required session: {Method} {Route}, session: {TokenType}, origin: {Origin}",
                request?.Method,
                (request?.HttpContext.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText,
                tokenType ?? "none",
                request?.Headers.Origin.ToString());

            if (!IsEnforced(configuration)) context.Succeed(requirement);
            return Task.CompletedTask;
        }
    }
}
