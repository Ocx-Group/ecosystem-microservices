using System.Security.Claims;
using Ecosystem.AccountService.Domain.Interfaces;

namespace Ecosystem.AccountService.Application.Services;

public interface IUploadFolderPolicy
{
    Task<bool> CanWriteAsync(string? sessionToken, string? folder);
}

/// <summary>
/// Keeps each affiliate inside their own folders. Requiring a session in the first place is the
/// job of the gateway, so a request without a readable token is not restricted here.
/// </summary>
public sealed class UploadFolderPolicy(IAccessTokenReader sessions, IUserAffiliateInfoRepository affiliates)
    : IUploadFolderPolicy
{
    public async Task<bool> CanWriteAsync(string? sessionToken, string? folder)
    {
        if (!sessions.IsAffiliate(sessionToken)) return true;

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

        // The name in the token is not enough: it can change while they are logged in.
        var session = sessions.Read(sessionToken)!;
        _ = long.TryParse(session.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id);
        _ = long.TryParse(session.FindFirst(AccessTokenWriter.BrandIdClaim)?.Value, out var brandId);
        var affiliate = await affiliates.GetAffiliateByIdAsync(id, brandId);
        return owner.Equals(affiliate?.Username, StringComparison.OrdinalIgnoreCase);
    }
}
