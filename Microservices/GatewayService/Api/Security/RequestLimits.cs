using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;

namespace Ecosystem.GatewayService.Api.Security;

/// <summary>
/// How many requests each caller can make. Everyone has their own allowance, so one of them using it up
/// does not leave the others without service.
/// </summary>
public static class RequestLimits
{
    /// <summary>For signing in and recovering the password, which take the service much more work.</summary>
    public const string SignInPolicy = "sign-in";

    /// <summary>The name the routes of appsettings.json use.</summary>
    private const string DefaultPolicy = "global";

    /// <summary>The ingress writes it over whatever the caller sent.</summary>
    private const string AddressHeaderName = "X-Real-IP";

    private static readonly object CallerItem = new();

    public static IServiceCollection AddRequestLimits(this IServiceCollection services, IConfiguration configuration)
        => services.AddRateLimiter(options =>
        {
            var permits = configuration.GetValue("RateLimiting:PermitLimit", 100);
            var signInPermits = configuration.GetValue("RateLimiting:LoginPermitLimit", 30);
            var window = TimeSpan.FromSeconds(configuration.GetValue("RateLimiting:WindowSeconds", 10));
            var queue = configuration.GetValue("RateLimiting:QueueLimit", 10);

            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
                await context.HttpContext.Response.WriteAsJsonAsync(new
                {
                    success = false,
                    code = StatusCodes.Status429TooManyRequests,
                    message = "Too many requests. Please try again later.",
                }, cancellationToken);

            options.AddPolicy(DefaultPolicy, context => Limit(
                context.Items[CallerItem] as string ?? AddressOf(context), permits, window, queue));
            // By address even with a session: a session must not give more attempts.
            options.AddPolicy(SignInPolicy, context => Limit(AddressOf(context), signInPermits, window, queue));
        });

    public static IApplicationBuilder UseRequestLimits(this IApplicationBuilder app)
        => app
            .Use(async (context, next) =>
            {
                context.Items[CallerItem] = await SessionAccountAsync(context);
                await next(context);
            })
            .UseRateLimiter();

    private static RateLimitPartition<string> Limit(string caller, int permits, TimeSpan window, int queue)
        => RateLimitPartition.GetFixedWindowLimiter(caller, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = window,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = queue,
        });

    /// <summary>The account of a valid session, or null. An invented one must not count apart.</summary>
    private static async Task<string?> SessionAccountAsync(HttpContext context)
    {
        var session = await context.AuthenticateAsync(SessionProtection.Scheme);
        return session.Principal?.FindFirstValue(ClaimTypes.NameIdentifier) is { } account
            ? $"{session.Principal.FindFirstValue("token_type")}:{account}"
            : null;
    }

    private static string AddressOf(HttpContext context)
        => context.Request.Headers[AddressHeaderName].ToString() is { Length: > 0 } address
            ? $"address:{address}"
            : $"address:{context.Connection.RemoteIpAddress}";
}
