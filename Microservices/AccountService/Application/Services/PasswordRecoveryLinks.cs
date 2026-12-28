using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ecosystem.AccountService.Application.Settings;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.AccountService.Domain.Models;
using Microsoft.Extensions.Options;

namespace Ecosystem.AccountService.Application.Services;

public interface IPasswordRecoveryLinks
{
    /// <summary>A code for the link that is mailed. The ones sent before go on working.</summary>
    Task<string> CreateAsync(UsersAffiliate affiliate);

    /// <summary>Whose link it is and when it was sent, or null when it is not valid (any more).</summary>
    Task<(UsersAffiliate Affiliate, DateTime SentAt)?> FindAsync(string? code, long brandId);
}

/// <summary>
/// The code carries the account, when it expires and a signature. The signature also covers the current
/// password and what is stored in the account, so changing the password ends every link at once.
/// </summary>
public sealed class PasswordRecoveryLinks(
    IUserAffiliateInfoRepository affiliates, IOptions<JwtSettings> settings, TimeProvider clock) : IPasswordRecoveryLinks
{
    // The reset screen gives ten minutes to open the link and another ten to write the password.
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(20);

    private readonly byte[] _key = HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(settings.Value.Key), "password-recovery"u8);

    public async Task<string> CreateAsync(UsersAffiliate affiliate)
    {
        // Whatever is there stays: it may be the code of a withdrawal in progress, and anyone can ask for a link.
        if (string.IsNullOrEmpty(affiliate.VerificationCode))
        {
            // As long as the codes stored until now, 36 characters.
            affiliate.VerificationCode = $"rst-{Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()}";
            await affiliates.UpdateVerificationCodeAffiliateAsync(affiliate);
        }

        var expiresAt = clock.GetUtcNow().Add(Lifetime).ToUnixTimeSeconds();
        return $"{affiliate.Id}-{expiresAt}-{Convert.ToHexString(Sign(affiliate, expiresAt)).ToLowerInvariant()}";
    }

    public async Task<(UsersAffiliate Affiliate, DateTime SentAt)?> FindAsync(string? code, long brandId)
    {
        if (code?.Split('-') is not [var account, var expiry, { Length: 2 * HMACSHA256.HashSizeInBytes } signature]
            || !int.TryParse(account, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || !long.TryParse(expiry, NumberStyles.None, CultureInfo.InvariantCulture, out var expiresAt)
            || expiresAt <= clock.GetUtcNow().ToUnixTimeSeconds()
            || !signature.All(char.IsAsciiHexDigit))
            return null;

        var affiliate = await affiliates.GetAffiliateByIdAsync(id, brandId);
        if (string.IsNullOrEmpty(affiliate?.VerificationCode)
            || !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(signature), Sign(affiliate, expiresAt)))
            return null;

        // Signed, so it is one of the dates written above.
        return (affiliate, DateTime.UnixEpoch.AddSeconds(expiresAt).Subtract(Lifetime));
    }

    private byte[] Sign(UsersAffiliate affiliate, long expiresAt)
        => HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(
            $"{affiliate.Id}\n{expiresAt}\n{affiliate.VerificationCode}\n{affiliate.Password}"));
}
