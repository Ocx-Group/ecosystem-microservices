using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Ecosystem.AccountService.Application.Settings;
using Ecosystem.AccountService.Domain.Models;
using Microsoft.Extensions.Options;

namespace Ecosystem.AccountService.Application.Services;

/// <summary>Identifies an affiliate. It never carries a role, so it opens no administrative route.</summary>
public sealed class AffiliateAccessTokenIssuer(IOptions<JwtSettings> options)
    : IAffiliateAccessTokenIssuer
{
    public const string TokenType = "affiliate";
    private const int MaxLifetimeMinutes = 30 * 24 * 60;

    private readonly JwtSettings _settings = options.Value;

    public string Issue(UsersAffiliate affiliate)
        => AccessTokenWriter.Write(
            _settings,
            [
                new Claim(JwtRegisteredClaimNames.Sub, affiliate.Id.ToString()),
                new Claim(ClaimTypes.NameIdentifier, affiliate.Id.ToString()),
                new Claim(ClaimTypes.Name, affiliate.Username),
                new Claim(AccessTokenWriter.BrandIdClaim, affiliate.BrandId.ToString()),
                new Claim(AccessTokenWriter.TokenTypeClaim, TokenType),
                new Claim(AccessTokenWriter.StampClaim,
                    AccessTokenWriter.Stamp(_settings, TokenType, affiliate.Id, affiliate.Password)),
            ],
            Math.Clamp(_settings.AffiliateTokenLifetimeMinutes, 5, MaxLifetimeMinutes));
}
