using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Api.ProblemHandling;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("internal/companies/{companyId:guid}/finance/accounting/hmrc-sandbox")]
[Authorize(Policy = CompanyPolicies.AccountingAdmin)]
[RequireCompanyContext]
public sealed class InternalFinanceHmrcSandboxController(IHmrcSandboxService service,
    FinanceInitializationProblemHandler problems, ILogger<InternalFinanceHmrcSandboxController> logger)
    : InternalFinanceControllerBase(problems, logger)
{
    private Guid Actor => ResolveActorId() ?? throw new UnauthorizedAccessException();
    [HttpGet("status")]
    public Task<ActionResult<HmrcSandboxStatus>> Status(Guid companyId, CancellationToken ct) => ExecuteReadAsync(() => service.StatusAsync(companyId, Actor, ct));
    [HttpPost("connect")]
    public Task<ActionResult<HmrcSandboxAuthorization>> Connect(Guid companyId, HmrcSandboxConnectRequest request, CancellationToken ct) => ExecuteWriteAsync(() => service.ConnectAsync(companyId, Actor, request, ct));
    [HttpPost("callback")]
    public Task<ActionResult<HmrcSandboxStatus>> Callback(Guid companyId, HmrcSandboxCallbackRequest request, CancellationToken ct) => ExecuteWriteAsync(() => service.CompleteAsync(companyId, Actor, request, ct));
    [HttpPost("disconnect")]
    public Task<ActionResult<HmrcSandboxStatus>> Disconnect(Guid companyId, CancellationToken ct) => ExecuteWriteAsync(() => service.DisconnectAsync(companyId, Actor, ct));
    [HttpPost("obligations/query")]
    public Task<ActionResult<IReadOnlyList<HmrcSandboxObligation>>> Obligations(Guid companyId, HmrcSandboxObligationsRequest request, CancellationToken ct) => ExecuteReadAsync(() => service.ObligationsAsync(companyId, Actor, request, ct));
    [HttpPost("review")]
    public Task<ActionResult<HmrcSandboxReview>> Review(Guid companyId, HmrcSandboxReviewRequest request, CancellationToken ct) => ExecuteReadAsync(() => service.ReviewAsync(companyId, Actor, request, ct));
    [HttpPost("submissions")]
    public Task<ActionResult<HmrcSandboxSubmissionDto>> Queue(Guid companyId, HmrcSandboxQueueRequest request, CancellationToken ct) => ExecuteWriteAsync(() => service.QueueAsync(companyId, Actor, request, ct));
    [HttpGet("submissions")]
    public Task<ActionResult<IReadOnlyList<HmrcSandboxSubmissionDto>>> Submissions(Guid companyId, CancellationToken ct) => ExecuteReadAsync(() => service.SubmissionsAsync(companyId, Actor, ct));
    [HttpPost("submissions/{id:guid}/reconcile")]
    public Task<ActionResult<HmrcSandboxSubmissionDto>> Reconcile(Guid companyId, Guid id, HmrcSandboxReconcileRequest request, CancellationToken ct) => ExecuteWriteAsync(() => service.ReconcileAsync(companyId, Actor, id, request.Browser, ct));
}
