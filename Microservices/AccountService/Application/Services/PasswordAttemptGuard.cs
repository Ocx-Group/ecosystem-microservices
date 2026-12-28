using System.Collections.Concurrent;

namespace Ecosystem.AccountService.Application.Services;

public enum PasswordAttempt
{
    Accepted,
    Rejected,
    Blocked,
}

public interface IPasswordAttemptGuard
{
    /// <param name="account">Whose password it is. Every limit is per account, so nobody else is affected.</param>
    /// <param name="address">Where the attempt comes from, or null when it is not known.</param>
    /// <param name="isValid">Not called while the account is blocked.</param>
    Task<PasswordAttempt> TryAsync(string account, string? address, Func<Task<bool>> isValid);
}

/// <summary>
/// Stops guessing. A few mistakes only block the address they come from: an outsider must not be able
/// to keep the owner out. The higher limit is for attempts spread over many addresses.
/// </summary>
public sealed class PasswordAttemptGuard(TimeProvider clock) : IPasswordAttemptGuard
{
    private const int MaxFailuresPerAddress = 10;
    private const int MaxFailuresPerAccount = 100;
    private const int EntriesBeforeCleaning = 10_000;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<(string Account, string? Address), Failures> _failures = new();

    public async Task<PasswordAttempt> TryAsync(string account, string? address, Func<Task<bool>> isValid)
    {
        var limits = new List<((string, string?) Key, int Max)> { ((account, null), MaxFailuresPerAccount) };
        if (!string.IsNullOrWhiteSpace(address)) limits.Add(((account, address), MaxFailuresPerAddress));

        var now = clock.GetUtcNow();
        if (limits.Any(limit => _failures.TryGetValue(limit.Key, out var failures)
                                && failures.ExpiresAt > now && failures.Count >= limit.Max))
            return PasswordAttempt.Blocked;

        if (await isValid())
        {
            // Only their own mistakes: the ones from elsewhere still count.
            if (limits.Count > 1) _failures.TryRemove(limits[1].Key, out _);
            return PasswordAttempt.Accepted;
        }

        foreach (var (key, _) in limits)
            _failures.AddOrUpdate(key, _ => new Failures(1, now + Window), (_, failures) =>
                failures.ExpiresAt > now ? failures with { Count = failures.Count + 1 } : new Failures(1, now + Window));
        RemoveExpired(now);
        return PasswordAttempt.Rejected;
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        if (_failures.Count < EntriesBeforeCleaning) return;
        foreach (var entry in _failures.Where(entry => entry.Value.ExpiresAt <= now))
            _failures.TryRemove(entry);
    }

    private readonly record struct Failures(int Count, DateTimeOffset ExpiresAt);
}
