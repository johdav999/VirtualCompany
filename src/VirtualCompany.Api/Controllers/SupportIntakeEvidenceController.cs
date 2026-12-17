using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Support;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Support;

namespace VirtualCompany.Api.Controllers;

[ApiController, Route("api/support/intake"), Authorize(Policy = CompanyPolicies.CompanyMember), RequireCompanyContext]
[TypeFilter(typeof(SupportResponsibilityFilter))]
public sealed class SupportIntakeEvidenceController(ISupportIntakeEvidenceService evidence, ICompanyContextAccessor context) : ControllerBase
{
    private Guid Company => context.CompanyId ?? throw new UnauthorizedAccessException();
    private Guid Actor => context.UserId ?? throw new UnauthorizedAccessException();

    [HttpGet("queue")]
    public Task<SupportIntakeQueue> Queue(CancellationToken ct) => evidence.QueueAsync(Company, ct);
    [HttpGet("cases/{caseId:guid}")]
    public async Task<ActionResult<SupportIntakeCaseEvidence>> Case(Guid caseId, CancellationToken ct) =>
        await evidence.CaseAsync(Company, caseId, ct) is { } result ? Ok(result) : NotFound();
    [HttpPost("cases/{caseId:guid}/messages/{messageId:guid}/confirm-separate")]
    public async Task<IActionResult> Confirm(Guid caseId, Guid messageId, CancellationToken ct) =>
        await evidence.ConfirmAsync(Company, Actor, caseId, messageId, ct) ? Ok(true) : NotFound();
    [HttpPost("failures/{id:guid}/retry")]
    public async Task<IActionResult> Retry(Guid id, CancellationToken ct) =>
        await evidence.RetryAsync(Company, Actor, id, ct) ? Ok(true) : NotFound();
    [HttpGet("cases/{caseId:guid}/files/{fileId:guid}")]
    public async Task<IActionResult> FileContent(Guid caseId, Guid fileId, CancellationToken ct)
    {
        VirtualCompany.Application.Mailbox.MailboxAttachmentContent? content;
        try { content = await evidence.DownloadAsync(Company, Actor, caseId, fileId, ct); }
        catch (SupportEvidenceUnavailableException ex)
        {
            return Problem(statusCode: ex.Code == "blocked" ? 422 : 503, extensions: new Dictionary<string, object?> { ["code"] = ex.Code });
        }
        if (content == null) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(content.Content, "application/octet-stream", content.FileName);
    }
}
