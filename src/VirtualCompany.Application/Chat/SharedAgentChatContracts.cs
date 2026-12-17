using VirtualCompany.Shared.Contracts.Chat;

namespace VirtualCompany.Application.Chat;

public sealed record SendSharedAgentChatMessageCommand(string Body, Guid? AgentId, Guid ClientRequestId);

public sealed record SharedAgentChatAgentDto(
    Guid Id, string DisplayName, string RoleName, string Department, string? AvatarUrl, bool CanReceive);

public sealed record SharedAgentChatMessageDto(
    Guid Id, string SenderType, Guid? SenderId, string? SenderName, string Body, DateTime CreatedAt, Guid? AgentId,
    Guid? ApprovalId = null, SharedAgentChatOverdueInvoices? OverdueInvoices = null,
    SharedAgentChatInvoiceFollowUp? InvoiceFollowUp = null, Guid? PostingApprovalBillId = null);

public sealed record SharedAgentChatPageDto(
    IReadOnlyList<SharedAgentChatAgentDto> Agents,
    IReadOnlyList<SharedAgentChatMessageDto> Messages,
    bool HasOlder,
    Guid CurrentUserId);

public interface ISharedAgentChatService
{
    Task<SharedAgentChatPageDto> GetAsync(Guid companyId, DateTimeOffset? before, Guid? beforeId, CancellationToken cancellationToken);
    Task<SharedAgentChatSubmission> SendAsync(Guid companyId, SendSharedAgentChatMessageCommand command, CancellationToken cancellationToken);
    Task<IAsyncEnumerable<SharedAgentChatAnswerUpdate>> OpenAnswerStreamAsync(
        Guid companyId, Guid clientRequestId, CancellationToken cancellationToken);
}

public sealed record SharedAgentChatReplyRequested(Guid CompanyId, Guid UserMessageId, Guid AgentId, string Language)
{
    public const string Topic = "company.shared_agent_chat.reply_requested";
}

public interface ISharedAgentChatReplyDispatcher
{
    Task DispatchAsync(SharedAgentChatReplyRequested request, CancellationToken cancellationToken);
}
