using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Documents;
using VirtualCompany.Infrastructure.Observability;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Documents;

namespace VirtualCompany.Api.Controllers;

[ApiController, RequireCompanyContext]
[Route("api/companies/{companyId:guid}/document-onboarding")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
public sealed class DocumentOnboardingController(IDocumentOnboardingService service) : ControllerBase
{
    [HttpPost, Authorize(Policy = CompanyPolicies.CompanyManager)]
    [EnableRateLimiting(PlatformRateLimitPolicyNames.Tasks)]
    public async Task<ActionResult<DocumentOnboardingReport>> Start(Guid companyId, CancellationToken ct)
    {
        await service.QueueAsync(companyId, ct);
        return Ok(await service.ReadAsync(companyId, null, ct));
    }

    [HttpGet]
    public async Task<ActionResult<DocumentOnboardingReport>> Read(Guid companyId, [FromQuery] string? section, CancellationToken ct)
    {
        if (section is not null && !DocumentOnboardingSections.All.Contains(section)) return BadRequest();
        return Ok(await service.ReadAsync(companyId, section, ct));
    }

    [HttpGet("refresh"), Authorize(Policy = CompanyPolicies.CompanyManager)]
    public Task<DocumentationRefreshState> RefreshState(Guid companyId, [FromQuery] Guid? runId, CancellationToken ct) =>
        service.GetRefreshStateAsync(companyId, ct, runId);

    [HttpGet("refresh/progress"), Authorize(Policy = CompanyPolicies.CompanyManager)]
    public Task<DocumentationRefreshProgress> RefreshProgress(Guid companyId, [FromQuery] Guid? runId, CancellationToken ct) =>
        service.GetRefreshProgressAsync(companyId, runId, ct);

    [HttpPut("refresh"), Authorize(Policy = CompanyPolicies.CompanyAdmin)]
    public async Task<ActionResult<DocumentationRefreshState>> SetRefreshMode(Guid companyId, SetDocumentationRefreshMode request, CancellationToken ct)
    {
        if (!DocumentationRefreshModes.IsValid(request.Mode)) return BadRequest();
        await service.SetRefreshModeAsync(companyId, request.Mode, ct);
        return Ok(await service.GetRefreshStateAsync(companyId, ct));
    }

    [HttpPost("refresh"), Authorize(Policy = CompanyPolicies.CompanyManager)]
    [EnableRateLimiting(PlatformRateLimitPolicyNames.Tasks)]
    public async Task<DocumentationRefreshState> Refresh(Guid companyId, CancellationToken ct)
    {
        var runId = Guid.NewGuid();
        await service.QueueAsync(companyId, ct, runId);
        return await service.GetRefreshStateAsync(companyId, ct, runId);
    }

    [HttpPost("refresh/{threadId:guid}"), Authorize(Policy = CompanyPolicies.CompanyManager)]
    [EnableRateLimiting(PlatformRateLimitPolicyNames.Tasks)]
    public async Task<ActionResult<DocumentationRefreshState>> ConfirmRefresh(Guid companyId, Guid threadId, CancellationToken ct)
    {
        var runId = Guid.NewGuid();
        try { await service.RefreshThreadAsync(companyId, threadId, ct, runId); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException) { return Conflict(); }
        return Ok(await service.GetRefreshStateAsync(companyId, ct, runId));
    }
}

