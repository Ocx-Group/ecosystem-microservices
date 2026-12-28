using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Ecosystem.AccountService.Application.Settings;
using Ecosystem.AccountService.Domain.Interfaces;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Ecosystem.AccountService.Application.Services;

public interface IUploadFolderPolicy
{
    Task<bool> CanWriteAsync(string? sessionToken, string? folder);
}

/// <summary>
/// Keeps each affiliate inside their own folders. Requiring a session in the first place is the
/// job of the gateway, so a request without a readable token is not restricted here.
/// </summary>
public sealed class UploadFolderPolicy(IOptions<JwtSettings> options, IUserAffiliateInfoRepository affiliates)
    : IUploadFolderPolicy
{
    private readonly JwtSettings _settings = options.Value;

    public async Task<bool> CanWriteAsync(string? sessionToken, string? folder)
    {
        var session = Read(sessionToken);
        if (session?.FindFirst(AccessTokenWriter.TokenTypeClaim)?.Value != AffiliateAccessTokenIssuer.TokenType)
            return true;

        var segments = (folder ?? string.Empty).Replace('\\', '/').Trim('/').Split('/');
        if (segments.Contains("..")) return false;

        var owner = segments switch
        {
            ["affiliates", var userName] => userName,
            ["affiliates", "profile", var userName] => userName,
            ["tickets", var userName, ..] => userName,
            _ => null,
        };
        if (string.IsNullOrEmpty(owner)) return false;

        // The name in the token is not enough: affiliates can change it while they are logged in.
        _ = long.TryParse(session.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id);
        _ = long.TryParse(session.FindFirst(AccessTokenWriter.BrandIdClaim)?.Value, out var brandId);
        var affiliate = await affiliates.GetAffiliateByIdAsync(id, brandId);
        return owner.Equals(affiliate?.Username, StringComparison.OrdinalIgnoreCase);
    }

    private ClaimsPrincipal? Read(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;

        try
        {
            return new JwtSecurityTokenHandler().ValidateToken(token, new TokenValidationParameters
            {
                ValidIssuer = _settings.Issuer,
                ValidAudience = _settings.Audience,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_settings.Key)),
                // An expired token still says who the affiliate is, and must not lift the restriction.
                ValidateLifetime = false,
            }, out _);
        }
        catch (Exception e) when (e is SecurityTokenException or ArgumentException)
        {
            return null;
        }
    }
}
