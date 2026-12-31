using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.Domain.Core.MultiTenancy;

namespace Ecosystem.AccountService.Application.Services;

public interface ISuperAdministration
{
    /// <summary>Whether the request comes from the session of a super administrator. Without a session, it does not.</summary>
    Task<bool> IsAskingAsync();
}

/// <summary>
/// Looks at the role they have now, not at the one their session was opened with.
/// </summary>
public sealed class SuperAdministration(IUserRepository users, ISessionAccount session, ITenantContext tenant)
    : ISuperAdministration
{
    public async Task<bool> IsAskingAsync()
        => session.PanelUserId is { } id
           && AdminAccessTokenIssuer.IsSuperAdministrator(await users.GetUserByIdAsync(id, tenant.TenantId));
}
