using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Application.Sales;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Api.Controllers;

[ApiController, Route("api/marketing/campaigns/{campaignId:guid}/acquisition"), RequireCompanyContext]
[Authorize(Policy = CompanyPolicies.CompanyMember), TypeFilter(typeof(MarketingResponsibilityFilter))]
public sealed class MarketingAcquisitionController(ICampaignAcquisitionService acquisition, ICompanyContextAccessor context) : ControllerBase
{
    private Guid Company => context.CompanyId ?? throw new UnauthorizedAccessException();
    private Guid UserId => context.UserId ?? throw new UnauthorizedAccessException();
    [HttpGet]
    public async Task<ActionResult<CampaignAcquisitionReport>> Get(Guid campaignId, CancellationToken ct) =>
        await acquisition.ReportAsync(Company, campaignId, ct) is { } result ? Ok(result) : NotFound();

    [HttpPost("offers/{variantId:guid}/versions/{briefVersion:int}/link"), Authorize(Policy = CompanyPolicies.CompanyManager)]
    public async Task<ActionResult<CampaignOfferLink>> Link(Guid campaignId, Guid variantId, int briefVersion, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try { return await acquisition.IssueAsync(Company, campaignId, variantId, briefVersion, UserId, ct) is { } result ? Ok(result) : Conflict(); }
        catch (InvalidOperationException) { return Conflict(); }
    }

    [HttpPost("welcome"), Authorize(Policy = CompanyPolicies.CompanyManager)]
    public async Task<ActionResult<bool>> Welcome(Guid campaignId, SaveWelcomeEmails input, CancellationToken ct)
    {
        try { return await acquisition.SaveWelcomeAsync(Company, campaignId, input, UserId, ct) ? Ok(true) : NotFound(); }
        catch (ArgumentException) { return BadRequest(); }
        catch (InvalidOperationException) { return Conflict(); }
    }

    [HttpPost("meetings/{meetingId:guid}/confirm-demo"), Authorize(Policy = CompanyPolicies.CompanyManager)]
    public async Task<ActionResult<bool>> ConfirmDemo(Guid campaignId, Guid meetingId, CancellationToken ct) =>
        await acquisition.ConfirmDemoAsync(Company, campaignId, meetingId, UserId, ct) ? Ok(true) : NotFound();
}

[ApiController, AllowAnonymous, Route("api/public/campaign-offers/{token}")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class PublicCampaignOfferController(ICampaignAcquisitionService acquisition) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PublicCampaignOffer>> Get(string token, CancellationToken ct) =>
        await acquisition.OpenAsync(token, ct) is { } result ? Ok(result) : NotFound();

    [HttpPost]
    public async Task<ActionResult> Submit(string token, CampaignInquiry inquiry, CancellationToken ct)
    {
        if (inquiry.Name?.Length is not (> 0 and <= 160) || inquiry.Email?.Length is not (> 0 and <= 256) ||
            inquiry.CompanyName?.Length > 200 || inquiry.Message?.Length > 2000 ||
            inquiry.Utm?.Count > 5 || inquiry.Utm?.Any(x => x.Key.Length > 10 || x.Value?.Length > 120) == true) return BadRequest();
        try { return await acquisition.SubmitAsync(token, inquiry, ct) ? Accepted() : NotFound(); }
        catch (SalesValidationException) { return BadRequest(); }
        catch (InvalidOperationException) { return Conflict(); }
    }
}
