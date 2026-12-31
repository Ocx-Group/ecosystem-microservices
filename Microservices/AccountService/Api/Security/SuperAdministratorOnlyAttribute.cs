using Ecosystem.AccountService.Application.Services;
using Ecosystem.Infra.IoC.MultiTenancy;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Ecosystem.AccountService.Api.Security;

/// <summary>
/// For what decides who the administrators are. The gateway already checks it; this is for whoever does not come
/// through there.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class SuperAdministratorOnlyAttribute : ActionFilterAttribute
{
    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (await context.HttpContext.RequestServices.GetRequiredService<ISuperAdministration>().IsAskingAsync())
            await next();
        else
            context.Result = new SessionForbiddenResult();
    }
}
