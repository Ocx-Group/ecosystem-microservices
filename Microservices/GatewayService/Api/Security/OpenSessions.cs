using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.Extensions.Caching.Memory;

namespace Ecosystem.GatewayService.Api.Security;

/// <summary>
/// Whether a valid session is still open. Changing the password closes the ones opened with the previous one,
/// which the account service recognizes by the stamp they carry. So does changing the role of a panel user.
/// </summary>
/// <remarks>
/// What it answers is good for a while, so a session closes some seconds after the change. While it does not
/// answer, the last thing it said stands, and the sessions it has said nothing about are taken as open:
/// otherwise nobody could use the other services either.
/// </remarks>
public sealed class OpenSessions(
    IHttpClientFactory clients, IMemoryCache cache, TimeProvider clock, IConfiguration configuration,
    ILogger<OpenSessions> logger)
{
    private const string StampClaim = "pwd_stamp";

    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PauseAfterFailure = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Remembered = TimeSpan.FromHours(1);

    /// <summary>What the clocks of this service and the one that opens the sessions may differ.</summary>
    private static readonly TimeSpan ClockDifference = TimeSpan.FromSeconds(30);

    private static readonly Known Nothing = new(null, DateTimeOffset.MinValue);

    private readonly string _accountService =
        configuration["ReverseProxy:Clusters:account-cluster:Destinations:default:Address"]
        ?? throw new InvalidOperationException("The address of the account service is not configured.");

    private long _pausedUntil;

    /// <summary>How often a session is looked at again.</summary>
    public TimeSpan Recheck { get; } =
        TimeSpan.FromSeconds(configuration.GetValue("SessionProtection:RecheckSeconds", 30));

    /// <param name="session">Already validated. Without a session, there is none to be closed.</param>
    public async Task<bool> IsOpenAsync(ClaimsPrincipal session)
    {
        if (session.FindFirstValue("token_type") is not { } tokenType
            || !long.TryParse(session.FindFirstValue(ClaimTypes.NameIdentifier), out var account)
            || !long.TryParse(session.FindFirstValue("brand_id"), out var brand))
            return true;

        var address = $"/internal/sessions/{Uri.EscapeDataString(tokenType)}/{account}?brandId={brand}";
        var now = clock.GetUtcNow();

        var known = await LookAsync(address, now - Recheck);
        if (known.State is null || known.State.Accepts(session)) return true;
        if (known.LookedAt - OpenedAt(session) > ClockDifference) return false;

        // Opened after that, perhaps by whoever has just changed the password.
        known = await LookAsync(address, now);
        return known.LookedAt < now || known.State is null || known.State.Accepts(session);
    }

    /// <summary>What is known, asking again when it is older than <paramref name="notBefore"/>.</summary>
    private async Task<Known> LookAsync(string address, DateTimeOffset notBefore)
    {
        var known = cache.Get<Known>(address) ?? Nothing;
        var now = clock.GetUtcNow();
        if (known.LookedAt >= notBefore || now.UtcTicks < Interlocked.Read(ref _pausedUntil)) return known;

        try
        {
            using var timeout = new CancellationTokenSource(AnswerTimeout);
            using var client = clients.CreateClient(nameof(OpenSessions));
            var state = await client.GetFromJsonAsync<State>(new Uri(new Uri(_accountService), address), timeout.Token);
            // Counted from before asking: the password may change while it answers.
            return cache.Set(address, new Known(state, now), new MemoryCacheEntryOptions { SlidingExpiration = Remembered });
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _pausedUntil, (clock.GetUtcNow() + PauseAfterFailure).UtcTicks);
            logger.LogWarning(ex, "The account service does not say which sessions are closed: the rest are let through");
            return known;
        }
    }

    private static DateTimeOffset OpenedAt(ClaimsPrincipal session)
        => long.TryParse(session.FindFirstValue("nbf"), out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : DateTimeOffset.MinValue;

    private sealed record Known(State? State, DateTimeOffset LookedAt);

    /// <param name="Role">Null when it says nothing about roles, as for affiliates.</param>
    private sealed record State(string? Stamp, bool AcceptsUnstamped, string? Role)
    {
        public bool Accepts(ClaimsPrincipal session)
            => (session.FindFirstValue(StampClaim) is { } stamp ? stamp == Stamp : AcceptsUnstamped)
               && (Role is null || Role == (session.FindFirstValue(ClaimTypes.Role) ?? ""));
    }
}
