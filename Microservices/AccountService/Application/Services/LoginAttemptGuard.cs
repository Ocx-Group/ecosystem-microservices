using System.Net;
using System.Security.Cryptography;
using System.Text;
using Ecosystem.AccountService.Application.Settings;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.Domain.Core.Caching;
using Microsoft.Extensions.Options;

namespace Ecosystem.AccountService.Application.Services;

/// <param name="Account">See <see cref="LoginAccounts"/>.</param>
/// <param name="CallerAddress">What the network says, or null when nobody vouches for it.</param>
/// <param name="ReportedAddress">What the page says. It is what is kept with each login.</param>
public sealed record LoginAttempt(
    string Account, long AccountId, long BrandId, string Password, string? CallerAddress, string? ReportedAddress);

/// <summary>Names the failed logins are counted under.</summary>
public static class LoginAccounts
{
    public static string Affiliate(long id) => $"login:affiliate:{id}";
    public static string PanelUser(long id) => $"login:user:{id}";
}

public interface ILoginAttemptGuard
{
    /// <param name="isValid">Not called when the attempt is blocked.</param>
    Task<PasswordAttempt> TryAsync(LoginAttempt attempt, Func<Task<bool>> isValid);
}

/// <summary>
/// The limits of <see cref="IPasswordAttemptGuard"/> plus one for a password that keeps failing on
/// different accounts. Neither keeps the owner out: from an address where they already signed in, they have
/// attempts of their own. That address is not proof of anything, so those are limited as well.
/// </summary>
public sealed class LoginAttemptGuard(
    IPasswordAttemptGuard guard, IAttemptCounter counter, ILoginMovementsRepository logins, IOptions<JwtSettings> settings)
    : ILoginAttemptGuard
{
    private const int MaxAccountsPerPassword = 10;
    private static readonly TimeSpan PasswordWindow = TimeSpan.FromHours(24);

    /// <summary>Nothing that is stored may say which password somebody typed.</summary>
    private readonly byte[] _key = HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(settings.Value.Key), "failed-passwords"u8);

    public async Task<PasswordAttempt> TryAsync(LoginAttempt attempt, Func<Task<bool>> isValid)
    {
        var result = await TryFromAnywhereAsync(attempt, isValid);
        if (result is not PasswordAttempt.Blocked || !await IsUsualPlaceAsync(attempt)) return result;

        return await guard.TryAsync($"{attempt.Account}:usual", attempt.ReportedAddress, isValid);
    }

    private async Task<PasswordAttempt> TryFromAnywhereAsync(LoginAttempt attempt, Func<Task<bool>> isValid)
    {
        var password = PasswordKey(attempt);
        var onThisAccount = $"{password}:{attempt.Account}";

        // Typing the same mistake again does not make it one more account.
        var isNew = await counter.AddAsync(onThisAccount, PasswordWindow) == 1;
        var counts = false;
        try
        {
            if (isNew && await counter.AddAsync(password, PasswordWindow) > MaxAccountsPerPassword)
                return PasswordAttempt.Blocked;

            var result = await guard.TryAsync(attempt.Account, attempt.CallerAddress, isValid);
            counts = result is PasswordAttempt.Rejected;
            return result;
        }
        finally
        {
            if (isNew && !counts)
            {
                await counter.TakeBackAsync(password);
                await counter.ClearAsync(onThisAccount);
            }
        }
    }

    private async Task<bool> IsUsualPlaceAsync(LoginAttempt attempt)
        => IPAddress.TryParse(attempt.ReportedAddress, out _)
           && await logins.HasLoggedInFromAsync(attempt.AccountId, attempt.BrandId, attempt.ReportedAddress);

    private string PasswordKey(LoginAttempt attempt)
    {
        var hash = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(attempt.Password));
        return $"login:password:{attempt.BrandId}:{Convert.ToHexString(hash, 0, 16)}";
    }
}
