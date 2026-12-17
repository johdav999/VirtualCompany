namespace VirtualCompany.Application.Mailbox;

public static class AgentMailboxEmailTools
{
    public const string Scope = "mailbox";
    public const string ListSenders = "mailbox.list_senders";
    public const string ListDrafts = "mailbox.list_drafts";
    public const string GetDraft = "mailbox.get_draft";
    public const string CreateDraft = "mailbox.create_draft";
    public const string EditDraft = "mailbox.edit_draft";
    public const string SendDraft = "mailbox.send_draft";
    public const string DeliveryRequested = "mailbox.agent_email.delivery_requested";
    public const string DraftRecordType = "agent_email_draft";
}

public sealed record AgentMailboxSender(Guid ConnectionId, string EmailAddress, string Provider, string Purpose);

public sealed record AgentEmailDraftInput(Guid? SenderConnectionId, string? Recipient, string? Subject, string? Body)
{
    public string? SenderEmail { get; init; }
}

public sealed record AgentEmailDraftView(Guid DraftId, int Version, Guid SenderConnectionId, string SenderEmail,
    string? Recipient, string Subject, string Body, string Status, string? FailureCode = null, string? ProviderMessageId = null);

public sealed record AgentEmailDeliveryRequested(Guid CompanyId, Guid DraftId, int Version, Guid ApprovalRequestId);

public interface IAgentEmailDraftService
{
    Task<IReadOnlyList<AgentMailboxSender>> ListSendersAsync(Guid companyId, Guid userId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AgentEmailDraftView>> ListDraftsAsync(Guid companyId, Guid userId, CancellationToken cancellationToken);
    Task<AgentEmailDraftView?> GetDraftAsync(Guid companyId, Guid userId, Guid draftId, CancellationToken cancellationToken);
    Task<AgentEmailDraftView> CreateAsync(Guid companyId, Guid userId, Guid operationId, AgentEmailDraftInput input,
        CancellationToken cancellationToken);
    Task<AgentEmailDraftView> EditAsync(Guid companyId, Guid userId, Guid draftId, int expectedVersion, AgentEmailDraftInput input,
        CancellationToken cancellationToken);
    Task<AgentEmailDraftView> QueueSendAsync(Guid companyId, Guid userId, Guid draftId, int expectedVersion, Guid approvalRequestId,
        CancellationToken cancellationToken);
}

public interface IAgentEmailDeliveryDispatcher
{
    Task DispatchAsync(AgentEmailDeliveryRequested request, CancellationToken cancellationToken);
}

public sealed class AgentEmailDraftException(string reasonCode) : InvalidOperationException(reasonCode)
{
    public string ReasonCode { get; } = reasonCode;
}

public sealed record AgentMailboxDeliveryRequest(Guid CompanyId, Guid UserId, Guid ConnectionId, string Recipient,
    string Subject, string Body, string IdempotencyKey)
{
    public string? SenderAddress { get; init; }
}

public interface IAgentMailboxDeliveryTransport
{
    Task<MailboxSubmissionResult> SendAsync(AgentMailboxDeliveryRequest request, CancellationToken cancellationToken);
}
