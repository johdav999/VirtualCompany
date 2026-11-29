using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Application.Finance;

public interface IHmrcSandboxService
{
    Task<HmrcSandboxStatus> StatusAsync(Guid companyId, Guid actor, CancellationToken ct);
    Task<HmrcSandboxAuthorization> ConnectAsync(Guid companyId, Guid actor, HmrcSandboxConnectRequest request, CancellationToken ct);
    Task<HmrcSandboxStatus> CompleteAsync(Guid companyId, Guid actor, HmrcSandboxCallbackRequest request, CancellationToken ct);
    Task<HmrcSandboxStatus> DisconnectAsync(Guid companyId, Guid actor, CancellationToken ct);
    Task<IReadOnlyList<HmrcSandboxObligation>> ObligationsAsync(Guid companyId, Guid actor, HmrcSandboxObligationsRequest request, CancellationToken ct);
    Task<HmrcSandboxReview> ReviewAsync(Guid companyId, Guid actor, HmrcSandboxReviewRequest request, CancellationToken ct);
    Task<HmrcSandboxSubmissionDto> QueueAsync(Guid companyId, Guid actor, HmrcSandboxQueueRequest request, CancellationToken ct);
    Task<IReadOnlyList<HmrcSandboxSubmissionDto>> SubmissionsAsync(Guid companyId, Guid actor, CancellationToken ct);
    Task<HmrcSandboxSubmissionDto> ReconcileAsync(Guid companyId, Guid actor, Guid submissionId, HmrcBrowserEvidence browser, CancellationToken ct);
}

public interface IHmrcSandboxDispatcher
{
    Task DispatchAsync(Guid companyId, Guid submissionId, CancellationToken ct);
}
public sealed record HmrcSandboxSubmissionMessage(Guid CompanyId, Guid SubmissionId)
{
    public const string Topic = "finance.hmrc_sandbox.submission_requested";
}
