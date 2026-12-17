using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Support;
using VirtualCompany.Infrastructure.Tenancy;

namespace VirtualCompany.Api.Controllers;

[ApiController, Route("api/support/customer"), Authorize(Policy = CompanyPolicies.CompanyMember), RequireCompanyContext]
[TypeFilter(typeof(SupportResponsibilityFilter)), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SupportCustomerManagementController(ISupportCustomerPortal portal, ISupportCustomerArticles articles, ICompanyContextAccessor context) : ControllerBase
{
    private Guid Company => context.CompanyId ?? throw new UnauthorizedAccessException();
    private Guid Actor => context.UserId ?? throw new UnauthorizedAccessException();

    [HttpGet("cases/{id:guid}")]
    public Task<IActionResult> Access(Guid id, CancellationToken ct) => Run(async () => Ok(await portal.AccessAsync(Company, id, ct)));

    [HttpPost("cases/{id:guid}/receipt")]
    public Task<IActionResult> Receipt(Guid id, [FromBody] string reviewedText, CancellationToken ct) =>
        Run(async () => Ok(await portal.AcknowledgeAsync(Company, id, Actor, reviewedText, ct)));

    [HttpPost("cases/{id:guid}/access")]
    public Task<IActionResult> Change(Guid id, [FromQuery] bool revoke, CancellationToken ct) =>
        Run(async () => Ok(await portal.ChangeAccessAsync(Company, id, Actor, revoke, ct)));

    [HttpGet("feedback")]
    public async Task<SupportCustomerFeedback> Feedback(CancellationToken ct) => await portal.FeedbackAsync(Company, ct);

    [HttpGet("articles"), Authorize(Policy = CompanyPolicies.CompanyOwnerOrAdmin)]
    public async Task<SupportCustomerArticleManagement> Articles(CancellationToken ct) => await articles.ManageAsync(Company, ct);

    [HttpPost("articles"), Authorize(Policy = CompanyPolicies.CompanyOwnerOrAdmin)]
    public Task<IActionResult> Publish(SupportCustomerArticleInput input, CancellationToken ct) => Run(async () =>
    {
        await articles.PublishAsync(Company, Actor, input, ct);
        return NoContent();
    });

    [HttpDelete("articles/{id:guid}"), Authorize(Policy = CompanyPolicies.CompanyOwnerOrAdmin)]
    public Task<IActionResult> Withdraw(Guid id, CancellationToken ct) => Run(async () =>
    {
        await articles.WithdrawAsync(Company, Actor, id, ct);
        return NoContent();
    });

    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (ArgumentException) { return BadRequest(); }
        catch (InvalidOperationException ex) when (ex.Message == "receipt_changed") { return Conflict(); }
        catch (SupportReplyDraftSubmissionException) { return Conflict(); }
    }
}
