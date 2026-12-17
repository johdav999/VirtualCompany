using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Api.Controllers;

[ApiController, Route("api/marketing/publishing-calendar")]
[Authorize(Policy = CompanyPolicies.CompanyMember), RequireCompanyContext]
[TypeFilter(typeof(MarketingResponsibilityFilter))]
public sealed class MarketingPublishingCalendarController(IMarketingPublishingCalendar calendar, ICompanyContextAccessor context,
    IAuthorizationService authorization) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PublishingCalendarWeek>> Week(DateOnly? week, Guid? campaignId, CancellationToken ct)
    {
        try
        {
            var result = await calendar.ReadAsync(Company, week, campaignId, ct);
            var permission = await authorization.AuthorizeAsync(User, HttpContext, CompanyPolicies.CompanyManager);
            return Ok(result with { CanManage = permission.Succeeded });
        }
        catch (ArgumentOutOfRangeException) { return BadRequest(); }
    }

    [HttpPost, Authorize(Policy = CompanyPolicies.CompanyManager)]
    public Task<ActionResult<PublishingPostReceipt>> Prepare(ScheduleApprovedPost request, CancellationToken ct) =>
        Write(() => calendar.PrepareAsync(Company, UserId, request, ct));

    [HttpPost("{actionId:guid}/move"), Authorize(Policy = CompanyPolicies.CompanyManager)]
    public Task<ActionResult<PublishingPostReceipt>> Move(Guid actionId, MovePublishingPost request, CancellationToken ct) =>
        Write(() => calendar.MoveAsync(Company, UserId, actionId, request, ct));

    private Guid Company => context.CompanyId ?? throw new UnauthorizedAccessException();
    private Guid UserId => context.UserId ?? throw new UnauthorizedAccessException();
    private async Task<ActionResult<PublishingPostReceipt>> Write(Func<Task<PublishingPostReceipt>> action)
    {
        try { return Ok(await action()); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (DbUpdateConcurrencyException) { return Problem(statusCode: 409, detail: "ScheduleChanged"); }
        catch (MarketingPublishingConflictException ex) { return Problem(statusCode: 409, detail: ex.Message); }
    }
}
