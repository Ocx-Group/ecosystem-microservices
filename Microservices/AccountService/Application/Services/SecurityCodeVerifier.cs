using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.AccountService.Domain.Models;
using Ecosystem.Domain.Core.Caching;

namespace Ecosystem.AccountService.Application.Services;

public interface ISecurityCodeVerifier
{
    Task<bool> VerifyAsync(UsersAffiliate affiliate, string? code, bool isPasswordValid);
}

/// <summary>
/// Checks the code mailed for withdrawals. It is short, so it only stands a few wrong attempts. Asking for a
/// new one gives as many again, so the ones of the whole day are limited too.
/// </summary>
public sealed class SecurityCodeVerifier(IUserAffiliateInfoRepository affiliates, IAttemptCounter counter)
    : ISecurityCodeVerifier
{
    private const int MaxAttempts = 5;
    private const int MaxAttemptsPerDay = 20;

    public async Task<bool> VerifyAsync(UsersAffiliate affiliate, string? code, bool isPasswordValid)
    {
        // Attempts without the password do not count: they would let an outsider cancel the code.
        if (!isPasswordValid || string.IsNullOrEmpty(affiliate.VerificationCode)) return false;

        var key = $"security-code:{affiliate.Id}";
        var isBlocked = await counter.AddAsync(key, TimeSpan.FromDays(1)) > MaxAttemptsPerDay;
        var isValid = !isBlocked && code == affiliate.VerificationCode;
        if (isBlocked || isValid)
        {
            await counter.TakeBackAsync(key);
            return isValid;
        }

        affiliate.Attempts = (affiliate.Attempts ?? 0) + 1;
        if (affiliate.Attempts >= MaxAttempts) affiliate.VerificationCode = null;
        await affiliates.UpdateVerificationCodeAffiliateAsync(affiliate);
        return false;
    }
}
