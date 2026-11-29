using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Web.Services;

public sealed partial class FinanceApiClient
{
    private static string HmrcPath(Guid companyId) => $"internal/companies/{companyId}/finance/accounting/hmrc-sandbox";
    public Task<HmrcSandboxStatus?> GetHmrcSandboxStatusAsync(Guid companyId) => GetAsync<HmrcSandboxStatus>(companyId, HmrcPath(companyId) + "/status", false, default);
    public Task<IReadOnlyList<HmrcSandboxSubmissionDto>> GetHmrcSandboxSubmissionsAsync(Guid companyId) => GetListAsync<HmrcSandboxSubmissionDto>(companyId, HmrcPath(companyId) + "/submissions", default);
    public Task<HmrcSandboxAuthorization> ConnectHmrcSandboxAsync(Guid companyId, HmrcSandboxConnectRequest request) => HmrcPost<HmrcSandboxConnectRequest,HmrcSandboxAuthorization>(companyId, "connect", request);
    public Task<HmrcSandboxStatus> CompleteHmrcSandboxAsync(Guid companyId, HmrcSandboxCallbackRequest request) => HmrcPost<HmrcSandboxCallbackRequest,HmrcSandboxStatus>(companyId, "callback", request);
    public Task<HmrcSandboxStatus> DisconnectHmrcSandboxAsync(Guid companyId) => HmrcPost<object,HmrcSandboxStatus>(companyId, "disconnect", new());
    public Task<IReadOnlyList<HmrcSandboxObligation>> GetHmrcSandboxObligationsAsync(Guid companyId, HmrcSandboxObligationsRequest request) => HmrcPost<HmrcSandboxObligationsRequest,IReadOnlyList<HmrcSandboxObligation>>(companyId, "obligations/query", request);
    public Task<HmrcSandboxReview> ReviewHmrcSandboxAsync(Guid companyId, HmrcSandboxReviewRequest request) => HmrcPost<HmrcSandboxReviewRequest,HmrcSandboxReview>(companyId, "review", request);
    public Task<HmrcSandboxSubmissionDto> QueueHmrcSandboxAsync(Guid companyId, HmrcSandboxQueueRequest request) => HmrcPost<HmrcSandboxQueueRequest,HmrcSandboxSubmissionDto>(companyId, "submissions", request);
    public Task<HmrcSandboxSubmissionDto> ReconcileHmrcSandboxAsync(Guid companyId, Guid id, HmrcBrowserEvidence browser) => HmrcPost<HmrcSandboxReconcileRequest,HmrcSandboxSubmissionDto>(companyId, $"submissions/{id:D}/reconcile", new(browser));
    private Task<TResponse> HmrcPost<TRequest,TResponse>(Guid companyId, string action, TRequest request)
    {
        EnsureOnlineMutation();
        return SendCompanyScopedAsync<TRequest,TResponse>(companyId, HttpMethod.Post, HmrcPath(companyId) + "/" + action, request, default);
    }
}
