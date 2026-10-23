using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("api/marketing")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
[RequireCompanyContext]
[TypeFilter(typeof(MarketingResponsibilityFilter))]
public sealed class MarketingVideosController(ICompanyContextAccessor context, IMarketingVideoService videos, IMarketingVideoPublicationService publication) : ControllerBase
{
    private Guid CompanyId => context.CompanyId is { } id && id != Guid.Empty ? id : throw new UnauthorizedAccessException("A resolved company is required.");
    [HttpGet("video-production/config")]
    public MarketingVideoConfiguration Configuration() => videos.Configuration();
    [HttpGet("video-production/voices")]
    public async Task<ActionResult<IReadOnlyList<MarketingNarrationVoice>>> Voices(string provider, CancellationToken ct)
    {
        try { return Ok(await videos.VoicesAsync(provider, ct)); }
        catch (ArgumentException e) { return Problem(detail: e.Message, statusCode: 400); }
        catch (InvalidOperationException e) { return Problem(detail: e.Message, statusCode: 409); }
        catch (Exception e) when (e is VideoProductionException or HttpRequestException or System.Text.Json.JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        { return Problem(detail: "Could not load voices. Check the local studio and provider credentials, then retry.", statusCode: 503); }
    }
    [HttpGet("content/{briefId:guid}/videos")]
    public Task<IReadOnlyList<MarketingVideoDto>> List(Guid briefId, CancellationToken ct) => videos.ListAsync(CompanyId, briefId, ct);
    [HttpPost("content/{briefId:guid}/videos")]
    [Authorize(Policy = CompanyPolicies.CompanyManager)]
    public async Task<ActionResult<MarketingVideoDto>> Create(Guid briefId, CreateMarketingVideoRequest request, CancellationToken ct)
    {
        try { return Accepted(await videos.CreateAsync(CompanyId, context.UserId ?? throw new UnauthorizedAccessException(), briefId, request, ct)); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (ArgumentException e) { return Problem(detail: e.Message, statusCode: 400); }
        catch (InvalidOperationException e) { return Problem(detail: e.Message, statusCode: 409); }
    }
    [HttpDelete("videos/{id:guid}")]
    [Authorize(Policy = CompanyPolicies.CompanyManager)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        try { await videos.DeleteAsync(CompanyId, context.UserId ?? throw new UnauthorizedAccessException(), id, ct); return NoContent(); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException e) { return Problem(detail: e.Message, statusCode: 409); }
    }
    [HttpPost("videos/{id:guid}/cancel")]
    [Authorize(Policy = CompanyPolicies.CompanyManager)]
    public async Task<ActionResult<MarketingVideoDto>> Cancel(Guid id, CancellationToken ct)
    {
        try { var result = await videos.CancelAsync(CompanyId, id, ct); return result is null ? NotFound() : Ok(result); }
        catch (InvalidOperationException e) { return Problem(detail: e.Message, statusCode: 409); }
    }
    [HttpPost("videos/{id:guid}/revisions")]
    [Authorize(Policy = CompanyPolicies.CompanyManager)]
    public Task<ActionResult<MarketingVideoDto>> Revise(Guid id, ReviseMarketingVideoRequest request, CancellationToken ct) =>
        Command(() => videos.ReviseAsync(CompanyId, context.UserId ?? throw new UnauthorizedAccessException(), id, request, ct));
    [HttpPost("videos/{id:guid}/approval-review")]
    [Authorize(Policy = CompanyPolicies.CompanyManager)]
    public Task<ActionResult<MarketingVideoApprovalReview>> Review(Guid id, ReviewMarketingVideoRequest request, CancellationToken ct) =>
        Command(() => videos.ReviewAsync(CompanyId, context.UserId ?? throw new UnauthorizedAccessException(), id, request, ct));
    [HttpPost("videos/{id:guid}/approve")]
    [Authorize(Policy = CompanyPolicies.CompanyManager)]
    public Task<ActionResult<MarketingVideoDto>> Approve(Guid id, ApproveMarketingVideoRequest request, CancellationToken ct) =>
        Command(() => videos.ApproveAsync(CompanyId, id, request, ct));
    [HttpPost("videos/{id:guid}/publications")]
    [Authorize(Policy = CompanyPolicies.CompanyManager)]
    public Task<ActionResult<MarketingChannelActionDto>> Publish(Guid id, PublishMarketingVideoRequest request, CancellationToken ct) =>
        Command(() => publication.RequestAsync(CompanyId, context.UserId ?? throw new UnauthorizedAccessException(), id, request, ct));
    [HttpPost("video-publications/{id:guid}/resume")]
    [Authorize(Policy = CompanyPolicies.CompanyManager)]
    public Task<ActionResult<MarketingChannelActionDto>> ResumePublication(Guid id, CancellationToken ct) =>
        Command(() => publication.ResumeAsync(CompanyId, context.UserId ?? throw new UnauthorizedAccessException(), id, ct));
    private async Task<ActionResult<T>> Command<T>(Func<Task<T>> command)
    {
        try { return Ok(await command()); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (VirtualCompany.Application.Approvals.ApprovalDecisionForbiddenException) { return Forbid(); }
        catch (VirtualCompany.Application.Approvals.ApprovalValidationException e) { return Problem(detail: e.Message, statusCode: 409); }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException) { return Problem(detail: "The video review changed. Refresh before continuing.", statusCode: 409); }
        catch (Microsoft.EntityFrameworkCore.DbUpdateException) { return Problem(detail: "Another revision or review already exists. Refresh before continuing.", statusCode: 409); }
        catch (ArgumentException e) { return Problem(detail: e.Message, statusCode: 400); }
        catch (InvalidOperationException e) { return Problem(detail: e.Message, statusCode: 409); }
    }
    [HttpGet("videos/{id:guid}/content")]
    public async Task<IActionResult> Content(Guid id, CancellationToken ct)
    {
        try { var stream = await videos.OpenVideoAsync(CompanyId, id, ct); return stream is null ? NotFound() : File(stream, "video/mp4", enableRangeProcessing: true); }
        catch (FileNotFoundException) { return StatusCode(410); }
    }
}
