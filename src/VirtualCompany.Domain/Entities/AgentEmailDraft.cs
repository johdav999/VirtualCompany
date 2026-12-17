namespace VirtualCompany.Domain.Entities;

public static class AgentEmailDraftStatus
{
    public const string Draft = "draft";
    public const string Queued = "queued";
    public const string Sending = "sending";
    public const string Accepted = "accepted";
    public const string Failed = "failed";
    public const string ReconciliationRequired = "reconciliation_required";
}

public sealed class AgentEmailDraft : ICompanyOwnedEntity
{
    public const int RecipientMaximumLength = 254;
    public const int SubjectMaximumLength = 300;
    public const int BodyMaximumLength = 12000;

    private AgentEmailDraft() { }

    public AgentEmailDraft(Guid id, Guid companyId, Guid userId, Guid createOperationId, Guid senderConnectionId,
        string senderEmail, string? recipient, string subject, string body, DateTime nowUtc)
    {
        Id = RequiredId(id, nameof(id));
        CompanyId = RequiredId(companyId, nameof(companyId));
        UserId = RequiredId(userId, nameof(userId));
        CreateOperationId = RequiredId(createOperationId, nameof(createOperationId));
        SetContent(senderConnectionId, senderEmail, recipient, subject, body);
        Version = 1;
        Status = AgentEmailDraftStatus.Draft;
        CreatedUtc = nowUtc;
        Touch(nowUtc);
    }

    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid UserId { get; private set; }
    public Guid CreateOperationId { get; private set; }
    public Guid SenderConnectionId { get; private set; }
    public string SenderEmail { get; private set; } = null!;
    public string? Recipient { get; private set; }
    public string Subject { get; private set; } = null!;
    public string Body { get; private set; } = null!;
    public int Version { get; private set; }
    public string Status { get; private set; } = null!;
    public Guid StateStamp { get; private set; }
    public Guid? ApprovalRequestId { get; private set; }
    public string? ProviderMessageId { get; private set; }
    public string? FailureCode { get; private set; }
    public int DeliveryAttempts { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public DateTime? AcceptedUtc { get; private set; }

    public bool CanEdit => Status is AgentEmailDraftStatus.Draft or AgentEmailDraftStatus.Failed;

    public void Edit(Guid senderConnectionId, string senderEmail, string? recipient, string subject, string body, DateTime nowUtc)
    {
        if (!CanEdit)
            throw new InvalidOperationException("The email is locked for delivery.");

        if (Status == AgentEmailDraftStatus.Draft && senderConnectionId == SenderConnectionId && senderEmail == SenderEmail &&
            recipient == Recipient && subject == Subject && body == Body)
            return;

        SetContent(senderConnectionId, senderEmail, recipient, subject, body);
        Version = checked(Version + 1);
        Status = AgentEmailDraftStatus.Draft;
        ApprovalRequestId = null;
        FailureCode = null;
        DeliveryAttempts = 0;
        Touch(nowUtc);
    }

    public void Queue(Guid approvalRequestId, DateTime nowUtc)
    {
        RequireStatus(AgentEmailDraftStatus.Draft);
        ApprovalRequestId = RequiredId(approvalRequestId, nameof(approvalRequestId));
        Status = AgentEmailDraftStatus.Queued;
        Touch(nowUtc);
    }

    public void StartDelivery(DateTime nowUtc)
    {
        RequireStatus(AgentEmailDraftStatus.Queued);
        Status = AgentEmailDraftStatus.Sending;
        FailureCode = null;
        DeliveryAttempts = checked(DeliveryAttempts + 1);
        Touch(nowUtc);
    }

    public void Retry(string reason, DateTime nowUtc)
    {
        RequireStatus(AgentEmailDraftStatus.Sending);
        Status = AgentEmailDraftStatus.Queued;
        FailureCode = RequiredText(reason, 100, nameof(reason));
        Touch(nowUtc);
    }

    public void DeferBeforeProvider(DateTime nowUtc)
    {
        RequireStatus(AgentEmailDraftStatus.Sending);
        Status = AgentEmailDraftStatus.Queued;
        DeliveryAttempts--;
        Touch(nowUtc);
    }

    public void Accept(string? providerMessageId, DateTime nowUtc)
    {
        RequireStatus(AgentEmailDraftStatus.Sending);
        Status = AgentEmailDraftStatus.Accepted;
        var reference = providerMessageId?.Trim();
        ProviderMessageId = string.IsNullOrEmpty(reference) ? null : reference[..Math.Min(reference.Length, 256)];
        AcceptedUtc = nowUtc;
        Touch(nowUtc);
    }

    public void Fail(string reason, DateTime nowUtc)
    {
        if (Status is not (AgentEmailDraftStatus.Queued or AgentEmailDraftStatus.Sending))
            throw new InvalidOperationException("Only a delivery in progress may fail.");

        Status = AgentEmailDraftStatus.Failed;
        FailureCode = RequiredText(reason, 100, nameof(reason));
        Touch(nowUtc);
    }

    public void RequireReconciliation(string reason, DateTime nowUtc)
    {
        RequireStatus(AgentEmailDraftStatus.Sending);
        Status = AgentEmailDraftStatus.ReconciliationRequired;
        FailureCode = RequiredText(reason, 100, nameof(reason));
        Touch(nowUtc);
    }

    private void SetContent(Guid senderConnectionId, string senderEmail, string? recipient, string subject, string body)
    {
        SenderConnectionId = RequiredId(senderConnectionId, nameof(senderConnectionId));
        SenderEmail = RequiredText(senderEmail, 320, nameof(senderEmail));
        Recipient = string.IsNullOrWhiteSpace(recipient) ? null : RequiredText(recipient, RecipientMaximumLength, nameof(recipient));
        Subject = RequiredText(subject, SubjectMaximumLength, nameof(subject));
        Body = RequiredText(body, BodyMaximumLength, nameof(body));
    }

    private void Touch(DateTime nowUtc)
    {
        StateStamp = Guid.NewGuid();
        UpdatedUtc = nowUtc;
    }

    private void RequireStatus(string status)
    {
        if (Status != status)
            throw new InvalidOperationException("The email delivery state has changed.");
    }

    private static Guid RequiredId(Guid value, string name) =>
        value == Guid.Empty ? throw new ArgumentException("An email draft identifier is required.", name) : value;

    private static string RequiredText(string value, int maximumLength, string name) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximumLength
            ? value
            : throw new ArgumentException("An email draft value is invalid.", name);
}
