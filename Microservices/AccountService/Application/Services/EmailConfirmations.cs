using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ecosystem.AccountService.Application.Settings;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.AccountService.Domain.Models;
using Ecosystem.Domain.Core.Bus;
using Ecosystem.Domain.Core.Events;
using Microsoft.Extensions.Options;

namespace Ecosystem.AccountService.Application.Services;

public interface IEmailConfirmations
{
    /// <summary>Mails the link that confirms the email of the account.</summary>
    Task SendAsync(UsersAffiliate affiliate);

    /// <summary>Whose email the link confirms, or null when it is not one of ours or the email changed since.</summary>
    Task<UsersAffiliate?> FindAsync(string? code, long brandId);
}

/// <summary>
/// The code carries the account and a signature that covers its email, so only who reads that mailbox can
/// have it. It does not expire: it says nothing but that the mail arrived.
/// </summary>
public sealed class EmailConfirmations(
    IUserAffiliateInfoRepository affiliates, IEventBus eventBus, IOptions<JwtSettings> settings) : IEmailConfirmations
{
    private readonly byte[] _key = HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(settings.Value.Key), "email-confirmation"u8);

    public Task SendAsync(UsersAffiliate affiliate)
        => eventBus.Publish(new SendEmailEvent(
            "email_validation",
            affiliate.BrandId,
            affiliate.Email,
            affiliate.Username,
            new Dictionary<string, string>
            {
                { "userName", affiliate.Username },
                { "verificationCode", affiliate.VerificationCode ?? "" },
                { "confirmationCode", $"{affiliate.Id}-{Convert.ToHexString(Sign(affiliate)).ToLowerInvariant()}" }
            }));

    public async Task<UsersAffiliate?> FindAsync(string? code, long brandId)
    {
        if (code?.Split('-') is not [var account, { Length: 2 * HMACSHA256.HashSizeInBytes } signature]
            || !int.TryParse(account, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || !signature.All(char.IsAsciiHexDigit))
            return null;

        var affiliate = await affiliates.GetAffiliateByIdAsync(id, brandId);
        return affiliate is not null
               && CryptographicOperations.FixedTimeEquals(Convert.FromHexString(signature), Sign(affiliate))
            ? affiliate
            : null;
    }

    private byte[] Sign(UsersAffiliate affiliate)
        => HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes($"{affiliate.Id}\n{affiliate.Email}"));
}
