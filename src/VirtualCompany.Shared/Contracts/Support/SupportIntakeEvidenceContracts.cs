namespace VirtualCompany.Shared.Contracts.Support;

public sealed record SupportMailFile(Guid Id, string Name, long? Size);
public sealed record SupportSenderReview(Guid MessageId, Guid CaseId, string CaseNumber, string Sender, Guid ReferencedCaseId);
public sealed record SupportIntakeCaseEvidence(IReadOnlyList<SupportMailFile> Files, IReadOnlyList<SupportSenderReview> SenderReviews);
public sealed record SupportMailException(Guid Id, string Stage, string? Subject, int Attempts, DateTime? RetryUtc);
public sealed record SupportIntakeQueue(IReadOnlyList<SupportSenderReview> SenderReviews, IReadOnlyList<SupportMailException> Failures, int ReviewsTotal, int FailuresTotal);

