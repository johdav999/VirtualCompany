using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using VirtualCompany.Infrastructure.Finance;

namespace VirtualCompany.Api.Controllers;

internal sealed class XeroConnectionProblemAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        if (context.Exception is not XeroConnectionException failure) return;
        var status = failure.RequiresReconnect ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest;
        var problem = new ProblemDetails { Status = status, Detail = failure.Message };
        problem.Extensions["code"] = failure.RequiresReconnect ? "xero_reconnect_required" : "xero_connection_unavailable";
        context.Result = new ObjectResult(problem) { StatusCode = status };
        context.ExceptionHandled = true;
    }
}
