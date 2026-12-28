using Ecosystem.Domain.Core.Caching;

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

    /// <summary>Forgets the failures of an account whose owner has just proved who they are.</summary>
    Task ForgetAsync(string account);
}

/// <summary>
/// Stops guessing. A few mistakes only block the address they come from: an outsider must not be able
/// to keep the owner out. The higher limit is for attempts spread over many addresses.
/// </summary>
public sealed class PasswordAttemptGuard(IAttemptCounter counter) : IPasswordAttemptGuard
{
    private const int MaxFailuresPerAddress = 10;
    private const int MaxFailuresPerAccount = 100;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    public async Task<PasswordAttempt> TryAsync(string account, string? address, Func<Task<bool>> isValid)
    {
        var fromAddress = string.IsNullOrWhiteSpace(address) ? null : $"{account}:from:{address}";
        if (fromAddress is not null && await counter.AddAsync(fromAddress, Window) > MaxFailuresPerAddress)
        {
            await counter.TakeBackAsync(fromAddress);
            return PasswordAttempt.Blocked;
        }

        var isBlocked = await counter.AddAsync(account, Window) > MaxFailuresPerAccount;
        var isAccepted = false;
        try
        {
            isAccepted = !isBlocked && await isValid();
            return isBlocked ? PasswordAttempt.Blocked
                : isAccepted ? PasswordAttempt.Accepted
                : PasswordAttempt.Rejected;
        }
        finally
        {
            if (isBlocked || isAccepted) await counter.TakeBackAsync(account);
            // Only their own mistakes: the ones from elsewhere still count.
            if (fromAddress is not null && isAccepted) await counter.ClearAsync(fromAddress);
            if (fromAddress is not null && isBlocked) await counter.TakeBackAsync(fromAddress);
        }
    }

    public Task ForgetAsync(string account) => counter.ClearAsync(account);
}
