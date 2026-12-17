using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Application.Sales;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Infrastructure.Tenancy;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[RequireCompanyContext]
[Authorize(Policy = CompanyPolicies.CompanyManager)]
[TypeFilter(typeof(MarketingResponsibilityFilter))]
[Route("api/marketing/campaign-drafts")]
public sealed class MarketingCampaignDraftsController(ICompanyContextAccessor context, IMarketingOperationsService marketing, ICampaignPlanningService planning) : ControllerBase
{
    [HttpGet("{campaignId:guid}/goal")]
    public async Task<ActionResult<MarketingCampaignGoalEdit>> Goal(Guid campaignId, CancellationToken ct)
    {
        var goal = await planning.GetGoalAsync(context.CompanyId!.Value, campaignId, ct);
        return goal == null ? NotFound() : Ok(goal);
    }

    [HttpPut("{campaignId:guid}/goal")]
    public async Task<IActionResult> SaveGoal(Guid campaignId, MarketingCampaignGoalEdit request, CancellationToken ct)
    {
        try { return await planning.ConfigureInitiativeAsync(context.CompanyId!.Value, context.UserId!.Value, campaignId, request, ct) ? NoContent() : NotFound(); }
        catch (DbUpdateConcurrencyException) { return Problem(detail: "CampaignGoalChanged", statusCode: 409); }
        catch (MarketingCampaignInputException ex) { return Problem(detail: ex.Code, statusCode: 400); }
    }
    [HttpGet("defaults")]
    public Task<MarketingCampaignDefaults> Defaults(CancellationToken ct) =>
        marketing.GetCampaignDefaultsAsync(context.CompanyId!.Value, ct);

    [HttpPost]
    public async Task<ActionResult<MarketingCampaignCreated>> Create(CreateMarketingCampaign request, CancellationToken ct)
    {
        try { return Ok(await marketing.CreateCampaignAsync(context.CompanyId!.Value, context.UserId!.Value, request, ct)); }
        catch (MarketingCampaignInputException ex)
        {
            return Problem(detail: ex.Code, statusCode: ex.Code == "CampaignRequestChanged" ? 409 : 400);
        }
    }
}
