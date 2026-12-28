namespace Ecosystem.Domain.Core.MultiTenancy;

/// <summary>
/// The affiliate whose session makes the request, once the gateway has validated it.
/// Injected as Scoped, like <see cref="ITenantContext"/>.
/// </summary>
public interface ISessionAccount
{
    /// <summary>
    /// False when an affiliate names an account that is not theirs. The administration, and the
    /// calls between services, reach every account.
    /// </summary>
    bool CanUse(long accountId);

    /// <summary>The panel user of the session. Null for affiliates and for calls without a session.</summary>
    int? PanelUserId { get; }
}
