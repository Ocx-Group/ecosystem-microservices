using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Ecosystem.AccountService.Application.Settings;
using Microsoft.IdentityModel.Tokens;

namespace Ecosystem.AccountService.Application.Services;

/// <summary>Signs the session tokens that the gateway and the services validate.</summary>
internal static class AccessTokenWriter
{
    public const string BrandIdClaim = "brand_id";
    public const string TokenTypeClaim = "token_type";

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
