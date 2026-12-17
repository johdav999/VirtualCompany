namespace VirtualCompany.Application.Support;

public sealed record SupportCustomerAccessState(bool Configured, bool Delivered, bool Revoked, DateTime? ExpiresUtc, int? Score,
    string? ReceiptPreview = null, bool ReceiptQueued = false, string? ReceiptProblem = null);
public sealed record SupportCustomerCaseView(Guid CompanyId, string Company, string Number, string Subject, string Status, bool CanRate, int? Score, IReadOnlyList<SupportCustomerMessageView> Messages);
public sealed record SupportCustomerMessageView(bool FromCustomer, string Body, DateTime AtUtc);
public sealed record SupportCustomerReplyRequest(Guid OperationId, string Body);
public sealed record SupportCustomerRatingRequest(int Score);
public sealed record SupportCustomerFeedback(int Eligible, int Responses, int Positive);
public sealed record SupportCustomerArticleView(Guid Id, string Question, string Answer);
public sealed record SupportCustomerArticleInput(Guid DocumentId, string Question, string Answer);
public sealed record SupportCustomerArticleSource(Guid Id, string Title);
public sealed record SupportCustomerArticleManagement(IReadOnlyList<SupportCustomerArticleSource> Sources, IReadOnlyList<SupportCustomerArticleView> Articles);
