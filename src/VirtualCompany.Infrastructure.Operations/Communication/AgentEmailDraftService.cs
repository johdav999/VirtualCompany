using System.Net.Mail;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Communication;

public sealed partial class AgentEmailDraftService(
    VirtualCompanyDbContext db, ICompanyOutboxEnqueuer outbox, TimeProvider time) : IAgentEmailDraftService
{
    public async Task<IReadOnlyList<AgentMailboxSender>> ListSendersAsync(Guid companyId, Guid userId,
        CancellationToken cancellationToken)
    {
        await RequireMembershipAsync(companyId, userId, cancellationToken);
        var connections = await OwnedSenders(db, companyId, userId).AsNoTracking()
            .OrderBy(item => item.EmailAddress).ThenBy(item => item.Id).Take(100).ToListAsync(cancellationToken);
        return connections.Select(connection => new AgentMailboxSender(connection.Id, connection.EmailAddress,
            connection.Provider.ToStorageValue(), connection.Purpose.ToStorageValue())).ToArray();
    }

    public async Task<IReadOnlyList<AgentEmailDraftView>> ListDraftsAsync(Guid companyId, Guid userId,
        CancellationToken cancellationToken)
    {
        await RequireMembershipAsync(companyId, userId, cancellationToken);
        var drafts = await Drafts(companyId, userId).AsNoTracking()
            .OrderByDescending(draft => draft.UpdatedUtc).ThenBy(draft => draft.Id).Take(20)
            .ToListAsync(cancellationToken);
        return drafts.Select(ToView).ToArray();
    }

    public async Task<AgentEmailDraftView?> GetDraftAsync(Guid companyId, Guid userId, Guid draftId,
        CancellationToken cancellationToken)
    {
        await RequireMembershipAsync(companyId, userId, cancellationToken);
        var draft = await Drafts(companyId, userId).AsNoTracking()
            .SingleOrDefaultAsync(draft => draft.Id == draftId, cancellationToken);
        return draft is null ? null : ToView(draft);
    }

    public async Task<AgentEmailDraftView> CreateAsync(Guid companyId, Guid userId, Guid operationId, AgentEmailDraftInput input,
        CancellationToken cancellationToken)
    {
        await RequireMembershipAsync(companyId, userId, cancellationToken);
        if (operationId == Guid.Empty)
            throw new AgentEmailDraftException("mailbox_email_operation_invalid");

        var sameOperation = Drafts(companyId, userId).AsNoTracking().Where(draft => draft.CreateOperationId == operationId);
        var saved = await sameOperation.SingleOrDefaultAsync(cancellationToken);
        if (saved is not null)
            return ToView(saved);

        var recipient = NormalizeRecipient(input.Recipient);
        var subject = NormalizeSubject(input.Subject);
        var body = NormalizeBody(input.Body);
        var sender = await ResolveSenderAsync(companyId, userId, input.SenderConnectionId, input.SenderEmail, cancellationToken);
        var draft = new AgentEmailDraft(Guid.NewGuid(), companyId, userId, operationId, sender.Id, sender.EmailAddress,
            recipient, subject, body, time.GetUtcNow().UtcDateTime);
        db.AgentEmailDrafts.Add(draft);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return ToView(draft);
        }
        catch (DbUpdateException)
        {
            db.Entry(draft).State = EntityState.Detached;
            saved = await sameOperation.SingleOrDefaultAsync(cancellationToken);
            if (saved is not null)
                return ToView(saved);
            throw;
        }
    }

    public async Task<AgentEmailDraftView> EditAsync(Guid companyId, Guid userId, Guid draftId, int expectedVersion,
        AgentEmailDraftInput input, CancellationToken cancellationToken)
    {
        await RequireMembershipAsync(companyId, userId, cancellationToken);
        var draft = await RequireDraftAsync(companyId, userId, draftId, cancellationToken);
        RequireVersion(draft, expectedVersion);
        if (!draft.CanEdit)
            throw new AgentEmailDraftException("mailbox_email_draft_locked");

        var sender = await ResolveSenderAsync(companyId, userId,
            input.SenderConnectionId ?? (input.SenderEmail is null ? draft.SenderConnectionId : null),
            input.SenderEmail, cancellationToken);
        var recipient = input.Recipient is null ? draft.Recipient : NormalizeRecipient(input.Recipient);
        var subject = input.Subject is null ? draft.Subject : NormalizeSubject(input.Subject);
        var body = input.Body is null ? draft.Body : NormalizeBody(input.Body);
        draft.Edit(sender.Id, sender.EmailAddress, recipient, subject, body, time.GetUtcNow().UtcDateTime);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.Entry(draft).State = EntityState.Detached;
            throw new AgentEmailDraftException("mailbox_email_draft_stale");
        }
        return ToView(draft);
    }

    public async Task<AgentEmailDraftView> QueueSendAsync(Guid companyId, Guid userId, Guid draftId, int expectedVersion,
        Guid approvalRequestId, CancellationToken cancellationToken)
    {
        await RequireMembershipAsync(companyId, userId, cancellationToken);
        var draft = await RequireDraftAsync(companyId, userId, draftId, cancellationToken);
        RequireVersion(draft, expectedVersion);
        var request = new AgentEmailDeliveryRequested(companyId, draft.Id, draft.Version, approvalRequestId);
        if (await ReadMatchingApprovalAttemptAsync(db, request, userId, dispatching: false, cancellationToken) is null)
            throw new AgentEmailDraftException("mailbox_email_approval_required");

        if (draft.ApprovalRequestId == approvalRequestId)
            return ToView(draft);
        if (draft.Status != AgentEmailDraftStatus.Draft)
            throw new AgentEmailDraftException("mailbox_email_draft_locked");

        await ResolveSenderAsync(companyId, userId, draft.SenderConnectionId, draft.SenderEmail, cancellationToken);
        ValidateReadyForSend(draft.Recipient, draft.Subject, draft.Body);

        draft.Queue(approvalRequestId, time.GetUtcNow().UtcDateTime);
        outbox.Enqueue(companyId, AgentMailboxEmailTools.DeliveryRequested, request, correlationId: approvalRequestId.ToString("N"),
            idempotencyKey: DeliveryKey(draft));

        // The approval coordinator commits the decision, queued draft and outbox atomically.
        return ToView(draft);
    }

    internal static string DeliveryKey(AgentEmailDraft draft) => $"agent-email:{draft.CompanyId:N}:{draft.Id:N}:{draft.Version}";

    internal static IQueryable<MailboxConnection> OwnedSenders(VirtualCompanyDbContext db, Guid companyId, Guid userId) =>
        db.MailboxConnections.IgnoreQueryFilters().Where(connection => connection.CompanyId == companyId &&
            connection.UserId == userId && connection.Status == MailboxConnectionStatus.Active &&
            connection.CapabilityFlags.HasFlag(MailboxCapability.SendMessages));

    internal static Task<bool> IsActiveMemberAsync(VirtualCompanyDbContext db, Guid companyId, Guid userId,
        CancellationToken cancellationToken) =>
        db.CompanyMemberships.IgnoreQueryFilters().AnyAsync(membership => membership.CompanyId == companyId &&
            membership.UserId == userId && membership.Status == CompanyMembershipStatus.Active, cancellationToken);

    internal static async Task<ToolExecutionAttempt?> ReadMatchingApprovalAttemptAsync(VirtualCompanyDbContext db,
        AgentEmailDeliveryRequested request,
        Guid userId, bool dispatching, CancellationToken cancellationToken)
    {
        if (request.ApprovalRequestId == Guid.Empty)
            return null;

        var approvals = db.ApprovalRequests.IgnoreQueryFilters();
        if (dispatching)
            approvals = approvals.AsNoTracking();
        var approval = await approvals.SingleOrDefaultAsync(row => row.CompanyId == request.CompanyId &&
            row.Id == request.ApprovalRequestId && row.RequestedByUserId == userId, cancellationToken);
        if (approval is null || !approval.CanExecuteGuardedAction || approval.ToolName != AgentMailboxEmailTools.SendDraft ||
            approval.TargetEntityType != ApprovalTargetEntityType.Action.ToStorageValue() ||
            approval.ActionType != ToolActionType.Execute || approval.ToolExecutionAttemptId != approval.TargetEntityId)
            return null;

        var attempts = db.ToolExecutionAttempts.IgnoreQueryFilters();
        if (dispatching)
            attempts = attempts.AsNoTracking();
        var attempt = await attempts.SingleOrDefaultAsync(row => row.CompanyId == request.CompanyId &&
            row.Id == approval.TargetEntityId && row.AgentId == approval.AgentId && row.ApprovalRequestId == approval.Id &&
            row.ToolName == AgentMailboxEmailTools.SendDraft && row.ActionType == ToolActionType.Execute &&
            row.Scope == AgentMailboxEmailTools.Scope, cancellationToken);
        var matches = attempt is not null &&
            (dispatching ? attempt.Status == ToolExecutionStatus.Executed
                : attempt.Status is ToolExecutionStatus.AwaitingApproval or ToolExecutionStatus.Executed) &&
            attempt.RequestPayload.GetValueOrDefault("draftId") is JsonValue draftId &&
            (draftId.TryGetValue<Guid>(out var id) || draftId.TryGetValue<string>(out var text) && Guid.TryParse(text, out id)) &&
            id == request.DraftId &&
            attempt.RequestPayload.GetValueOrDefault("expectedVersion") is JsonValue version &&
            version.TryGetValue<int>(out var expectedVersion) && expectedVersion == request.Version;
        return matches ? attempt : null;
    }

    internal static void ValidateReadyForSend(string? recipient, string subject, string body)
    {
        if (NormalizeRecipient(recipient) is null)
            throw new AgentEmailDraftException("mailbox_email_recipient_required");
        NormalizeSubject(subject);
        NormalizeBody(body);
        if (PlaceholderPattern().IsMatch(subject) || PlaceholderPattern().IsMatch(body))
            throw new AgentEmailDraftException("mailbox_email_placeholders_unresolved");
    }

    private IQueryable<AgentEmailDraft> Drafts(Guid companyId, Guid userId) => db.AgentEmailDrafts.IgnoreQueryFilters()
        .Where(draft => draft.CompanyId == companyId && draft.UserId == userId);

    private async Task<AgentEmailDraft> RequireDraftAsync(Guid companyId, Guid userId, Guid draftId,
        CancellationToken cancellationToken) =>
        await Drafts(companyId, userId).SingleOrDefaultAsync(draft => draft.Id == draftId, cancellationToken)
        ?? throw new AgentEmailDraftException("mailbox_email_draft_not_found");

    private async Task RequireMembershipAsync(Guid companyId, Guid userId, CancellationToken cancellationToken)
    {
        if (companyId == Guid.Empty || userId == Guid.Empty || !await IsActiveMemberAsync(db, companyId, userId, cancellationToken))
            throw new AgentEmailDraftException("mailbox_access_denied");
    }

    private static void RequireVersion(AgentEmailDraft draft, int expectedVersion)
    {
        if (draft.Version != expectedVersion)
            throw new AgentEmailDraftException("mailbox_email_draft_stale");
    }

    private async Task<MailboxConnection> ResolveSenderAsync(Guid companyId, Guid userId, Guid? id, string? email,
        CancellationToken cancellationToken)
    {
        var choices = OwnedSenders(db, companyId, userId).AsNoTracking();
        if (id is Guid connectionId)
            choices = choices.Where(connection => connection.Id == connectionId);
        if (email is not null)
        {
            var address = email.Trim().ToLowerInvariant();
            if (address.Length is 0 or > 320 || address.Any(char.IsControl))
                throw new AgentEmailDraftException("mailbox_sender_unavailable");
            choices = choices.Where(connection => connection.EmailAddress.ToLower() == address);
        }

        var available = await choices.OrderBy(connection => connection.Id).Take(2).ToListAsync(cancellationToken);
        return available.Count switch
        {
            1 => available[0],
            0 => throw new AgentEmailDraftException("mailbox_sender_unavailable"),
            _ => throw new AgentEmailDraftException("mailbox_sender_required")
        };
    }

    private static string? NormalizeRecipient(string? recipient)
    {
        var value = recipient?.Trim();
        if (string.IsNullOrEmpty(value))
            return null;
        if (value.Length > AgentEmailDraft.RecipientMaximumLength || value.Any(char.IsControl) ||
            !MailAddress.TryCreate(value, out var address) || !string.Equals(value, address.Address, StringComparison.Ordinal))
            throw new AgentEmailDraftException("mailbox_email_recipient_invalid");
        return address.Address;
    }

    private static string NormalizeSubject(string? subject)
    {
        var value = subject?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > AgentEmailDraft.SubjectMaximumLength ||
            value.Any(char.IsControl) || value.Any(character => character is '\u2028' or '\u2029'))
            throw new AgentEmailDraftException("mailbox_email_subject_invalid");
        return value;
    }

    private static string NormalizeBody(string? body)
    {
        var value = body?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > AgentEmailDraft.BodyMaximumLength ||
            value.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t')))
            throw new AgentEmailDraftException("mailbox_email_body_invalid");
        return value;
    }

    private static AgentEmailDraftView ToView(AgentEmailDraft draft) => new(draft.Id, draft.Version, draft.SenderConnectionId,
        draft.SenderEmail, draft.Recipient, draft.Subject, draft.Body, draft.Status, draft.FailureCode, draft.ProviderMessageId);

    [GeneratedRegex(@"\{\{[^{}\r\n]{1,120}\}\}|\[\[[^\[\]\r\n]{1,120}\]\]|\[(?:[^\[\]\r\n]{0,80}(?:name|email|address|date|number|amount|reference|company|recipient|sender|kontakt|namn|företag|belopp|referens)[^\[\]\r\n]{0,40})\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderPattern();
}
