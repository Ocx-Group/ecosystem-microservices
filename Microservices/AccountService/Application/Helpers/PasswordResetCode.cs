using System.Security.Cryptography;
using System.Text;

namespace Ecosystem.AccountService.Application.Helpers;

/// <summary>
/// Code of the link that recovers a password. It carries its own expiry and only its hash is stored,
/// with a prefix that no other code has: the short ones sent for withdrawals never open the link.
/// </summary>
public static class PasswordResetCode
{
    // The reset screen gives ten minutes to open the link and another ten to write the password.
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(20);
    private const string StoredPrefix = "rst-";

    public static string Create(DateTimeOffset now)
        => $"{now.Add(Lifetime).ToUnixTimeSeconds()}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant()}";

    /// <summary>What to look for in the database, or null when the code has expired or is not one of these.</summary>
    public static string? ToStoredIfCurrent(string? code, DateTimeOffset now)
        => long.TryParse(code?.Split('-')[0], out var expiresAt) && expiresAt > now.ToUnixTimeSeconds()
            ? ToStored(code!)
            : null;

    /// <summary>As long as the codes stored until now, 36 characters. The expiry is part of the hash.</summary>
    public static string ToStored(string code)
        => StoredPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)))[..32].ToLowerInvariant();

    public static bool IsStored(string? value)
        => value?.StartsWith(StoredPrefix, StringComparison.Ordinal) is true;
}
