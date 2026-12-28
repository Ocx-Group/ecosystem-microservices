using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.AccountService.Domain.Models;

namespace Ecosystem.AccountService.Application.Services;

public interface ISecurityCodeVerifier
{
    Task<bool> VerifyAsync(UsersAffiliate affiliate, string? code, bool isPasswordValid);
}

/// <summary>Checks the code mailed for withdrawals. It is short, so it only stands a few wrong attempts.</summary>
public sealed class SecurityCodeVerifier(IUserAffiliateInfoRepository affiliates) : ISecurityCodeVerifier
{
    private const int MaxAttempts = 5;

    public async Task<bool> VerifyAsync(UsersAffiliate affiliate, string? code, bool isPasswordValid)
    {
        // Attempts without the password do not count: they would let an outsider cancel the code.
        if (!isPasswordValid || string.IsNullOrEmpty(affiliate.VerificationCode)) return false;
        if (code == affiliate.VerificationCode) return true;

        affiliate.Attempts = (affiliate.Attempts ?? 0) + 1;
        if (affiliate.Attempts >= MaxAttempts) affiliate.VerificationCode = null;
        await affiliates.UpdateVerificationCodeAffiliateAsync(affiliate);
        return false;
    }
}
