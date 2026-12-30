using Ecosystem.AccountService.Application.Services;
using Ecosystem.Infra.IoC.MultiTenancy;

namespace Ecosystem.AccountService.Api;

/// <summary>
/// Where the gateway asks whether a session is still open. It is not published: the gateway has no route that
/// leads here. Like the gRPC services, it takes no key.
/// </summary>
public static class SessionStateEndpoint
{
    private const string Prefix = "/internal/sessions/";

    public static void MapSessionStates(this IEndpointRouteBuilder endpoints)
    {
        TenantResolutionMiddleware.AddSkipPrefix(Prefix);
        endpoints.MapGet(Prefix + "{tokenType}/{accountId:long}",
            async (string tokenType, long accountId, long brandId, ISessionStates sessions) =>
                await sessions.FindAsync(tokenType, accountId, brandId) is { } state
                    ? Results.Ok(state)
                    : Results.NotFound());
    }
}
