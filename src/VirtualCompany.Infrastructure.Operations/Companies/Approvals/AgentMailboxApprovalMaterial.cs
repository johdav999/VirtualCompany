using System.Text.Json.Nodes;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Communication;

namespace VirtualCompany.Infrastructure.Companies;

internal static class AgentMailboxApprovalMaterial
{
    internal static bool IsSend(string? toolName) =>
        string.Equals(toolName, AgentMailboxEmailTools.SendDraft, StringComparison.OrdinalIgnoreCase);

    internal static Guid? ReadDraftId(IReadOnlyDictionary<string, JsonNode?> payload) =>
        payload.GetValueOrDefault("draftId") is JsonValue idNode &&
        (idNode.TryGetValue<Guid>(out var draftId) ||
            (idNode.TryGetValue<string>(out var text) && Guid.TryParse(text, out draftId))) && draftId != Guid.Empty
            ? draftId : null;

    internal static int? ReadExpectedVersion(IReadOnlyDictionary<string, JsonNode?> payload) =>
        payload.GetValueOrDefault("expectedVersion") is JsonValue node && node.TryGetValue<int>(out var version) && version > 0
            ? version : null;

    internal static async Task<AgentEmailDraftView> RequireCurrentVersionAsync(IAgentEmailDraftService service,
        Guid companyId, Guid userId, IReadOnlyDictionary<string, JsonNode?> payload, CancellationToken ct)
    {
        if (ReadDraftId(payload) is not Guid draftId)
            throw new AgentEmailDraftException("mailbox_email_draft_not_found");
        if (ReadExpectedVersion(payload) is not int version)
            throw new AgentEmailDraftException("mailbox_email_draft_stale");

        var draft = await service.GetDraftAsync(companyId, userId, draftId, ct)
            ?? throw new AgentEmailDraftException("mailbox_email_draft_not_found");
        if (version != draft.Version)
            throw new AgentEmailDraftException("mailbox_email_draft_stale");
        return draft;
    }

    internal static async Task<AgentEmailDraftView> RequireReadyForApprovalAsync(IAgentEmailDraftService service,
        Guid companyId, Guid userId, IReadOnlyDictionary<string, JsonNode?> payload, CancellationToken ct)
    {
        var draft = await RequireCurrentVersionAsync(service, companyId, userId, payload, ct);
        if (draft.Status != AgentEmailDraftStatus.Draft)
            throw new AgentEmailDraftException("mailbox_email_draft_locked");
        AgentEmailDraftService.ValidateReadyForSend(draft.Recipient, draft.Subject, draft.Body);
        var senders = await service.ListSendersAsync(companyId, userId, ct);
        if (!senders.Any(sender => sender.ConnectionId == draft.SenderConnectionId &&
            string.Equals(sender.EmailAddress, draft.SenderEmail, StringComparison.OrdinalIgnoreCase)))
            throw new AgentEmailDraftException("mailbox_sender_unavailable");
        return draft;
    }

    internal static object ReviewMaterial(ToolExecutionAttempt attempt, AgentEmailDraftView? draft) => new
    {
        attempt.ToolName,
        attempt.ToolVersion,
        attempt.AgentId,
        attempt.ActionType,
        attempt.Scope,
        attempt.RequestPayload,
        Draft = draft is null ? null : new
        {
            draft.DraftId,
            draft.Version,
            draft.SenderConnectionId,
            draft.SenderEmail,
            draft.Recipient,
            draft.Subject,
            draft.Body
        }
    };
}
