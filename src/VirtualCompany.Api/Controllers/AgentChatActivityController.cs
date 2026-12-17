using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Chat;
using VirtualCompany.Infrastructure.Tenancy;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("api/companies/{companyId:guid}/agent-chat/activity")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
[RequireCompanyContext]
public sealed class AgentChatActivityController(IAgentChatActivityQuery activity) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<AgentChatActivityDto>>> GetAsync(
        Guid companyId, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await activity.GetAsync(companyId, cancellationToken));
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }
}
