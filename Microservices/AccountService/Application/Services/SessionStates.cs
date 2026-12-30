using Ecosystem.AccountService.Application.Settings;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.Domain.Core.Caching;
using Microsoft.Extensions.Options;

namespace Ecosystem.AccountService.Application.Services;

/// <summary>Which sessions of an account are open.</summary>
/// <param name="Stamp">The one they have to carry, or null when none is open: the account was deleted, or is an inactive panel user.</param>
/// <param name="AcceptsUnstamped">Whether the ones opened before there were stamps go on.</param>
/// <param name="Role">The one the sessions of a panel user have to carry. Null for affiliates.</param>
public sealed record SessionState(string? Stamp, bool AcceptsUnstamped, string? Role = null);

public interface ISessionStates
{
    /// <summary>Null when there is no such kind of session.</summary>
    Task<SessionState?> FindAsync(string tokenType, long accountId, long brandId);

    /// <summary>To be called after storing the new password.</summary>
    Task PasswordChangedAsync(string tokenType, long accountId);
}

/// <summary>
/// The stamp comes from the stored password, so changing it closes the sessions opened with the previous one
/// without having to write them down anywhere.
/// </summary>
public sealed class SessionStates(
    IUserAffiliateInfoRepository affiliates, IUserRepository users, IAttemptCounter counter,
    IOptions<JwtSettings> settings) : ISessionStates
{
    /// <summary>
    /// How long the longest session without stamp lasts. Thirty days after this is published there are none
    /// left, and what is written down here for them can go.
    /// </summary>
    private static readonly TimeSpan UnstampedLifetime = TimeSpan.FromDays(30);

    public async Task<SessionState?> FindAsync(string tokenType, long accountId, long brandId)
    {
        string? password, role = null;
        bool open;
        switch (tokenType)
        {
            case AffiliateAccessTokenIssuer.TokenType:
                var affiliate = await affiliates.GetAffiliateByIdAsync(accountId, brandId);
                (open, password) = (affiliate is not null, affiliate?.Password);
                break;
            case AdminAccessTokenIssuer.TokenType:
                var user = accountId is > 0 and <= int.MaxValue
                    ? await users.GetUserByIdAsync((int)accountId, brandId)
                    : null;
                (open, password) = (user is not null && user.Status is not false, user?.Password);
                role = user is null ? null : AdminAccessTokenIssuer.RoleOf(user);
                break;
            default:
                return null;
        }

        return open
            ? new SessionState(
                AccessTokenWriter.Stamp(settings.Value, tokenType, accountId, password),
                await counter.CountAsync(ChangeOf(tokenType, accountId)) == 0,
                role)
            : new SessionState(null, false);
    }

    public Task PasswordChangedAsync(string tokenType, long accountId)
        => counter.AddAsync(ChangeOf(tokenType, accountId), UnstampedLifetime);

    private static string ChangeOf(string tokenType, long accountId) => $"password-changed:{tokenType}:{accountId}";
}
