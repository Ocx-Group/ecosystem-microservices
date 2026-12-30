using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Ecosystem.AccountService.Application.Settings;
using Ecosystem.AccountService.Domain.Models;
using Microsoft.Extensions.Options;

namespace Ecosystem.AccountService.Application.Services;

public sealed class AdminAccessTokenIssuer(IOptions<JwtSettings> options)
    : IAdminAccessTokenIssuer
{
    public const string TokenType = "admin";

    // A working day: every administrative action of the panel depends on this token.
    private const int MaxLifetimeMinutes = 12 * 60;

    private readonly JwtSettings _settings = options.Value;

    /// <summary>The roles that decide about the other users, named as in the menu of the panel.</summary>
    public static bool IsAdministrator(User? user) => user?.Rol?.Name is "Administrador" or "SUPER_ADMIN";

    /// <summary>The role as the sessions carry it.</summary>
    public static string RoleOf(User user) => user.Rol?.Name ?? string.Empty;

    public string Issue(User user)
        => AccessTokenWriter.Write(
            _settings,
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.Username),
                new Claim(ClaimTypes.Role, RoleOf(user)),
                new Claim(AccessTokenWriter.BrandIdClaim, user.BrandId.ToString()),
                new Claim(AccessTokenWriter.TokenTypeClaim, TokenType),
                new Claim(AccessTokenWriter.StampClaim,
                    AccessTokenWriter.Stamp(_settings, TokenType, user.Id, user.Password)),
            ],
            Math.Clamp(_settings.AdminTokenLifetimeMinutes, 5, MaxLifetimeMinutes));
}
