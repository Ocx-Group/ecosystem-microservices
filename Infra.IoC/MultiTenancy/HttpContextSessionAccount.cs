using System.Globalization;
using Ecosystem.Domain.Core.MultiTenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Ecosystem.Infra.IoC.MultiTenancy;

/// <summary>
/// Reads the account the gateway sends once it has validated the session. The gateway drops any value
/// that comes from outside, and only sends it for affiliates.
/// </summary>
public sealed class HttpContextSessionAccount(
    IHttpContextAccessor httpContextAccessor, ILogger<HttpContextSessionAccount> logger) : ISessionAccount
{
    private const string HeaderName = "X-Session-Account";

    /// <summary>Sent instead of the other one while sessions are not enforced.</summary>
    private const string ObservedHeaderName = "X-Session-Account-Observed";

    /// <summary>Only sent while sessions are enforced: without that nobody has checked who it is.</summary>
    private const string PanelUserHeaderName = "X-Session-Panel-User";

    public int? PanelUserId
        => int.TryParse(
            httpContextAccessor.HttpContext?.Request.Headers[PanelUserHeaderName].ToString(),
            NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;

    public bool CanUse(long accountId) => CanUse(httpContextAccessor.HttpContext, accountId, logger);

    /// <param name="accountId">Null for what belongs to no account in particular: only the administration.</param>
    public static bool CanUse(HttpContext? context, long? accountId, ILogger logger)
    {
        var isEnforced = context?.Request.Headers.ContainsKey(HeaderName) == true;
        var account = context?.Request.Headers[isEnforced ? HeaderName : ObservedHeaderName].ToString();
        if (string.IsNullOrEmpty(account) && !isEnforced) return true;
        if (accountId is not null && account == accountId.Value.ToString(CultureInfo.InvariantCulture)) return true;

        logger.LogWarning(
            "Session of account {SessionAccount} used for account {RequestedAccount}: {Method} {Path}",
            account, accountId, context!.Request.Method, context.Request.Path);
        return !isEnforced;
    }
}
