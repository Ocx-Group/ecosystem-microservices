using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Ecosystem.AccountService.Application.Settings;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Ecosystem.AccountService.Application.Services;

public interface IAccessTokenReader
{
    /// <summary>The session of the request, or null when it has none that this service signed.</summary>
    ClaimsPrincipal? Read(string? token);

    bool IsAffiliate(string? token);
}

/// <summary>
/// Says who is calling. Whether a session is needed, and whether it is still valid, is decided by the gateway.
/// </summary>
public sealed class AccessTokenReader(IOptions<JwtSettings> options) : IAccessTokenReader
{
    private readonly JwtSettings _settings = options.Value;

    public bool IsAffiliate(string? token)
        => Read(token)?.FindFirst(AccessTokenWriter.TokenTypeClaim)?.Value == AffiliateAccessTokenIssuer.TokenType;

    public ClaimsPrincipal? Read(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;

        try
        {
            return new JwtSecurityTokenHandler().ValidateToken(token, new TokenValidationParameters
            {
                ValidIssuer = _settings.Issuer,
                ValidAudience = _settings.Audience,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_settings.Key)),
                // An expired token still says who the affiliate is, and must not lift any restriction.
                ValidateLifetime = false,
            }, out _);
        }
        catch (Exception e) when (e is SecurityTokenException or ArgumentException)
        {
            return null;
        }
    }
}
