namespace VirtualCompany.Application.Support;

public interface ISupportCustomerPortal
{
    Task<string?> ReceiptAsync(Guid companyId, Guid caseId, string recipient, string? language, CancellationToken ct);
    Task RecordDeliveryAsync(Guid companyId, Guid caseId, CancellationToken ct);
    Task<SupportCustomerAccessState> AcknowledgeAsync(Guid companyId, Guid caseId, Guid actor, string reviewedText, CancellationToken ct);
    Task<SupportCustomerAccessState> AccessAsync(Guid companyId, Guid caseId, CancellationToken ct);
    Task<SupportCustomerAccessState> ChangeAccessAsync(Guid companyId, Guid caseId, Guid actor, bool revoke, CancellationToken ct);
    Task<SupportCustomerCaseView> ViewAsync(string token, CancellationToken ct);
    Task ReplyAsync(string token, SupportCustomerReplyRequest input, CancellationToken ct);
    Task RateAsync(string token, int score, CancellationToken ct);
    Task<SupportCustomerFeedback> FeedbackAsync(Guid companyId, CancellationToken ct);
}

public interface ISupportCustomerArticles
{
    Task<IReadOnlyList<SupportCustomerArticleView>> FindAsync(Guid companyId, string? search, CancellationToken ct);
    Task<SupportCustomerArticleManagement> ManageAsync(Guid companyId, CancellationToken ct);
    Task PublishAsync(Guid companyId, Guid actor, SupportCustomerArticleInput input, CancellationToken ct);
    Task WithdrawAsync(Guid companyId, Guid actor, Guid articleId, CancellationToken ct);
}
