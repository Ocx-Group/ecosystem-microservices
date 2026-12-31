using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;

namespace Ecosystem.Infra.IoC.Security;

public static class BrandAdministratorPolicy
{
    /// <summary>The administrators of a brand, with the names of their roles as in the menu of the panel.</summary>
    public static void AddBrandAdministratorPolicy(this AuthorizationOptions options)
        => options.AddPolicy("BrandAdministrator", policy => policy
            .RequireAuthenticatedUser()
            .RequireClaim("token_type", "admin")
            .RequireRole("Administrador", "SUPER_ADMIN")
            .RequireAssertion(context =>
                long.TryParse(context.User.FindFirstValue("brand_id"), out var brandId) && brandId > 0));
}
