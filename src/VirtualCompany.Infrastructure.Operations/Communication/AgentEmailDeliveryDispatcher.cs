using System.Globalization;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Communication;

public sealed class AgentEmailDeliveryDispatcher(
    VirtualCompanyDbContext db,
    IAgentMailboxDeliveryTransport transport,
    IAgentExecutionControlGate controls,
    IAgentEffectiveAuthorityResolver authority,
    IAuditEventWriter audit,
    TimeProvider time) : IAgentEmailDeliveryDispatcher
{
    private const int MaxDeliveryAttempts = 3;
    private static readonly TimeSpan ActiveAttemptWindow = TimeSpan.FromMinutes(2);

    public async Task DispatchAsync(AgentEmailDeliveryRequested request, CancellationToken cancellationToken)
    {
        var draft = await db.AgentEmailDrafts.IgnoreQueryFilters().SingleOrDefaultAsync(row =>
            row.CompanyId == request.CompanyId && row.Id == request.DraftId, cancellationToken);
        if (draft is null || draft.Version != request.Version || draft.ApprovalRequestId != request.ApprovalRequestId)
            return;

        var now = time.GetUtcNow().UtcDateTime;
        if (draft.Status == AgentEmailDraftStatus.Sending)
        {
            if (draft.UpdatedUtc > now - ActiveAttemptWindow)
                throw new MailboxProviderExecutionException("mailbox_delivery_in_progress", "The existing email delivery attempt has not finished.", true);

            draft.RequireReconciliation("mailbox_delivery_interrupted", now);
            await RecordOutcomeAsync(draft, null, cancellationToken);
            return;
        }
        if (draft.Status != AgentEmailDraftStatus.Queued)
            return;

        var approvedAttempt = await ReadApprovedSenderAsync(draft, request, cancellationToken);
        if (approvedAttempt is null)
        {
            draft.Fail("mailbox_email_delivery_permission_changed", now);
            await RecordOutcomeAsync(draft, null, cancellationToken);
            return;
        }
        if (await controls.IsPausedAsync(draft.CompanyId, approvedAttempt.AgentId, cancellationToken))
            throw PausedDelivery();

        try { AgentEmailDraftService.ValidateReadyForSend(draft.Recipient, draft.Subject, draft.Body); }
        catch (AgentEmailDraftException exception)
        {
            draft.Fail(exception.ReasonCode, now);
            await RecordOutcomeAsync(draft, approvedAttempt.AgentId, cancellationToken);
            return;
        }

        draft.StartDelivery(now);
        if (!await SaveIfCurrentAsync(draft, cancellationToken))
            return;

        // A restart never repeats a provider call for a dispatch claimed as sending.
        // Only a provider outcome that proves non-submission can queue a new attempt.
        await DeliverClaimedAsync(draft, request, approvedAttempt.AgentId, cancellationToken);
    }

    private async Task DeliverClaimedAsync(AgentEmailDraft draft, AgentEmailDeliveryRequested request, Guid agentId,
        CancellationToken cancellationToken)
    {
        var deliveryKey = AgentEmailDraftService.DeliveryKey(draft);
        Guid admissionId;
        try
        {
            if (await ReadApprovedSenderAsync(draft, request, cancellationToken) is null)
            {
                draft.Fail("mailbox_email_delivery_permission_changed", time.GetUtcNow().UtcDateTime);
                await RecordOutcomeAsync(draft, agentId, cancellationToken);
                return;
            }
            admissionId = await controls.AdmitAsync(draft.CompanyId, agentId, "agent_email_delivery",
                $"{deliveryKey}:{draft.DeliveryAttempts}", cancellationToken);
        }
        catch (ExecutionPausedException)
        {
            draft.DeferBeforeProvider(time.GetUtcNow().UtcDateTime);
            await SaveIfCurrentAsync(draft, cancellationToken);
            throw PausedDelivery();
        }
        catch (ExecutionControlConflictException)
        {
            draft.RequireReconciliation("mailbox_delivery_already_admitted", time.GetUtcNow().UtcDateTime);
            await RecordOutcomeAsync(draft, agentId, cancellationToken);
            return;
        }

        MailboxSubmissionResult? result = null;
        try
        {
            result = await transport.SendAsync(new AgentMailboxDeliveryRequest(draft.CompanyId, draft.UserId,
                draft.SenderConnectionId, draft.Recipient!, draft.Subject, draft.Body, deliveryKey)
            {
                SenderAddress = draft.SenderEmail
            }, cancellationToken);
        }
        catch (Exception)
        {
            // Once admitted, exceptions give no proof that the provider did not accept the message.
        }

        var now = time.GetUtcNow().UtcDateTime;
        var failureCode = SafeCode(result?.SafeFailureCode);
        switch (result?.Outcome)
        {
            case MailboxSubmissionOutcome.Accepted:
                draft.Accept(result.ProviderReference, now);
                break;
            case MailboxSubmissionOutcome.RetryableFailure when draft.DeliveryAttempts < MaxDeliveryAttempts:
                draft.Retry(failureCode, now);
                break;
            case MailboxSubmissionOutcome.PermanentFailure or MailboxSubmissionOutcome.AuthenticationRequired
                or MailboxSubmissionOutcome.RetryableFailure:
                draft.Fail(failureCode, now);
                break;
            default:
                draft.RequireReconciliation(result is null ? "mailbox_delivery_outcome_unknown" : failureCode, now);
                break;
        }

        var saved = await RecordOutcomeAsync(draft, agentId, CancellationToken.None);
        await controls.AcknowledgeAsync(draft.CompanyId, admissionId,
            saved && draft.Status != AgentEmailDraftStatus.ReconciliationRequired, CancellationToken.None);
        if (saved && draft.Status == AgentEmailDraftStatus.Queued)
            throw new MailboxProviderExecutionException(failureCode, "The connected mailbox could not accept this attempt. A bounded retry is queued.", true);
    }

    private async Task<ToolExecutionAttempt?> ReadApprovedSenderAsync(AgentEmailDraft draft, AgentEmailDeliveryRequested request,
        CancellationToken cancellationToken)
    {
        if (!await AgentEmailDraftService.IsActiveMemberAsync(db, draft.CompanyId, draft.UserId, cancellationToken))
            return null;

        var sender = await AgentEmailDraftService.OwnedSenders(db, draft.CompanyId, draft.UserId).AsNoTracking()
            .Where(item => item.Id == draft.SenderConnectionId).Select(item => item.EmailAddress)
            .SingleOrDefaultAsync(cancellationToken);
        if (!string.Equals(sender, draft.SenderEmail, StringComparison.OrdinalIgnoreCase))
            return null;
        var attempt = await AgentEmailDraftService.ReadMatchingApprovalAttemptAsync(db, request, draft.UserId,
            dispatching: true, cancellationToken);
        if (attempt is null)
            return null;

        try
        {
            var permissions = await authority.ResolveAsync(draft.CompanyId, attempt.AgentId, cancellationToken);
            return permissions.Find(attempt.ToolName, attempt.ActionType, attempt.Scope)?.IsUsable == true ? attempt : null;
        }
        catch (KeyNotFoundException)
        {
            return null;
        }
    }

    private async Task<bool> RecordOutcomeAsync(AgentEmailDraft draft, Guid? agentId, CancellationToken cancellationToken)
    {
        if (!await SaveIfCurrentAsync(draft, cancellationToken))
            return false;

        var outcome = draft.Status == AgentEmailDraftStatus.Accepted ? AuditEventOutcomes.Succeeded : AuditEventOutcomes.Failed;
        var summary = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv"
            ? "Leveransresultatet för agentens e-post sparades."
            : "The agent email delivery outcome was recorded.";
        await audit.WriteAsync(new AuditEventWriteRequest(draft.CompanyId, agentId.HasValue ? AuditActorTypes.Agent : AuditActorTypes.System,
            agentId, "mailbox.agent_email.delivery_outcome", "agent_email_draft", draft.Id.ToString("D"), outcome, summary,
            ["approval", "mailbox", "outbox"],
            Metadata: new Dictionary<string, string?>
            {
                ["approvalId"] = draft.ApprovalRequestId?.ToString("D"),
                ["senderConnectionId"] = draft.SenderConnectionId.ToString("D"),
                ["deliveryStatus"] = draft.Status,
                ["failureCode"] = draft.FailureCode,
                ["providerMessageId"] = draft.ProviderMessageId,
                ["idempotencyKey"] = AgentEmailDraftService.DeliveryKey(draft)
            }), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<bool> SaveIfCurrentAsync(AgentEmailDraft draft, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.Entry(draft).State = EntityState.Detached;
            return false;
        }
    }

    private static string SafeCode(string? code) => code is { Length: > 0 and <= 100 } &&
        code.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-')
        ? code
        : "mailbox_delivery_failed";

    private static MailboxProviderExecutionException PausedDelivery() =>
        new("mailbox_delivery_paused", "Agent email delivery is paused by execution controls.", true);
}
