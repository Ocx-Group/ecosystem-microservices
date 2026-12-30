using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Ecosystem.AccountService.Application.Settings;
using Microsoft.IdentityModel.Tokens;

namespace Ecosystem.AccountService.Application.Services;

/// <summary>Signs the session tokens that the gateway and the services validate.</summary>
internal static class AccessTokenWriter
{
    public const string BrandIdClaim = "brand_id";
    public const string TokenTypeClaim = "token_type";

    /// <summary>Tells the sessions opened with the current password from the ones before it.</summary>
    public const string StampClaim = "pwd_stamp";

    public static string Write(JwtSettings settings, IEnumerable<Claim> claims, int lifetimeMinutes)
    {
        Validate(settings);

        var now = DateTime.UtcNow;
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.Key)),
            SecurityAlgorithms.HmacSha256);

        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: settings.Issuer,
            audience: settings.Audience,
            claims: claims.Append(new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))),
            notBefore: now,
            expires: now.AddMinutes(lifetimeMinutes),
            signingCredentials: credentials));
    }

    /// <summary>
    /// Changes with the stored password. It is signed, because whoever has the token can read it, and covers
    /// the account, so it says nothing about who shares a password.
    /// </summary>
    public static string Stamp(JwtSettings settings, string tokenType, long accountId, string? storedPassword)
    {
        var key = HMACSHA256.HashData(Encoding.UTF8.GetBytes(settings.Key), "session-stamp"u8);
        var stamp = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{tokenType}\n{accountId}\n{storedPassword}"));
        return Convert.ToHexString(stamp, 0, 16).ToLowerInvariant();
    }

    private static void Validate(JwtSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Key) ||
            settings.Key.StartsWith("CHANGE_ME", StringComparison.OrdinalIgnoreCase) ||
            Encoding.UTF8.GetByteCount(settings.Key) < 32)
        {
            throw new InvalidOperationException(
                "Jwt:Key must be supplied from a secret and contain at least 32 bytes.");
        }

        if (string.IsNullOrWhiteSpace(settings.Issuer) ||
            string.IsNullOrWhiteSpace(settings.Audience))
        {
            throw new InvalidOperationException("Jwt issuer and audience are required.");
        }
    }
}
