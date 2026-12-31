using Ecosystem.Domain.Core.MultiTenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace Ecosystem.Infra.IoC.MultiTenancy;

/// <summary>
/// Affiliates only act on their own account. For the requests that name it in their body, which the
/// gateway does not read.
/// </summary>
/// <param name="argument">Argument of the action that carries the account.</param>
/// <param name="property">Property of that argument with the number of the account.</param>
[AttributeUsage(AttributeTargets.Method)]
public sealed class OwnAccountOnlyAttribute(string argument, string property) : ActionFilterAttribute
{
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        // What was not sent counts as nobody's account, so it is refused.
        context.ActionArguments.TryGetValue(argument, out var request);
        var account = Convert.ToInt64(request?.GetType().GetProperty(property)!.GetValue(request) ?? 0L);

        if (context.HttpContext.RequestServices.GetRequiredService<ISessionAccount>().CanUse(account)) return;

        context.Result = new SessionForbiddenResult();
    }
}

/// <summary>The same answer the gateway gives.</summary>
public sealed class SessionForbiddenResult : ObjectResult
{
    public SessionForbiddenResult() : base(new
    {
        success = false,
        code = StatusCodes.Status403Forbidden,
        reason = "session_forbidden",
        message = "Tu cuenta no tiene permiso para esta operación.",
    }) => StatusCode = StatusCodes.Status403Forbidden;
}
