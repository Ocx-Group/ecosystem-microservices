using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace Ecosystem.GatewayService.SessionTests;

/// <summary>Tokens like the ones the account service issues at login.</summary>
internal static class SessionTokens
{
    public const string Key = "gateway-tests-signing-key-with-at-least-32-bytes";
    public const string Issuer = "Ecosystem.Tests";

    public static string Admin() => Create("admin");
    public static string Affiliate() => Create("affiliate");

    public static string Create(
        string tokenType, long brandId = 1, TimeSpan? expiresIn = null,
        string key = Key, string issuer = Issuer, string audience = Issuer, string account = "9",
        string? stamp = null, TimeSpan? openedAgo = null, string? role = null)
        => Write(account, tokenType, role ?? (tokenType == "admin" ? "Administrador" : null), brandId, expiresIn ?? TimeSpan.FromMinutes(5), issuer, audience,
            new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256),
            stamp, openedAgo ?? TimeSpan.FromMinutes(55));

    public static string Unsigned(string tokenType)
        => Write("9", tokenType, "Administrador", 1, TimeSpan.FromMinutes(5), Issuer, Issuer, null);

    /// <summary>An affiliate session whose content was changed to say administrator.</summary>
    public static string Altered()
    {
        var affiliate = Affiliate().Split('.');
        var admin = Admin().Split('.');
        return $"{affiliate[0]}.{admin[1]}.{affiliate[2]}";
    }

    private static string Write(
        string account, string tokenType, string? role, long brandId, TimeSpan expiresIn, string issuer, string audience,
        SigningCredentials? credentials, string? stamp = null, TimeSpan? openedAgo = null)
    {
        var expires = DateTime.UtcNow.Add(expiresIn);
        var opened = openedAgo is { } ago ? DateTime.UtcNow - ago : expires.AddHours(-1);
        Claim[] stamps = stamp is null ? [] : [new Claim("pwd_stamp", stamp)];
        Claim[] roles = role is null ? [] : [new Claim(ClaimTypes.Role, role)];
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer, audience,
            [
                new Claim("sub", account),
                new Claim(ClaimTypes.Name, "maria"),
                new Claim("brand_id", brandId.ToString()),
                new Claim("token_type", tokenType),
                .. stamps, .. roles,
            ],
            opened < expires ? opened : expires.AddHours(-1), expires, credentials));
    }
}
