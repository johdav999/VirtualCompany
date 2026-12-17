using System.Data;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Agents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Security;

namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportReplyDraftService : ISupportReplyDraftService
{
    private readonly VirtualCompanyDbContext _dbContext;
    private readonly ISupportReplySourceAccess? _sourceAccess;
    private readonly IAuditEventWriter _audit;
    private readonly ISupportOutboundEmailSender _outboundEmailSender;
    private readonly ISupportKnowledgeContextProvider _knowledgeContextProvider;
    private readonly ISupportKnowledgeGapService _knowledgeGaps;
    private readonly ISupportReplySafetyPolicy _safetyPolicy;
    private readonly ICompanyOutboxEnqueuer? _outboxEnqueuer;
    private readonly IAgentReasoningGateway? _reasoningGateway;

    public SupportReplyDraftService(
        VirtualCompanyDbContext dbContext,
        IAuditEventWriter audit,
        ISupportOutboundEmailSender outboundEmailSender,
        ISupportKnowledgeContextProvider knowledgeContextProvider,
        ISupportKnowledgeGapService knowledgeGaps,
        ISupportReplySafetyPolicy? safetyPolicy = null,
        ICompanyOutboxEnqueuer? outboxEnqueuer = null,
        IAgentReasoningGateway? reasoningGateway = null, ISupportReplySourceAccess? sourceAccess = null)
    {
        _dbContext = dbContext; _sourceAccess = sourceAccess;
        _audit = audit;
        _outboundEmailSender = outboundEmailSender;
        _knowledgeContextProvider = knowledgeContextProvider;
        _knowledgeGaps = knowledgeGaps;
        _safetyPolicy = safetyPolicy ?? new DeterministicSupportReplySafetyPolicy(dbContext);
        _outboxEnqueuer = outboxEnqueuer;
        _reasoningGateway = reasoningGateway;
    }

    public async Task<SupportReplyDraftDto?> GenerateDraftAsync(Guid companyId, Guid userId, Guid supportCaseId, GenerateSupportReplyDraftRequest request, CancellationToken cancellationToken)
    {
        var supportCase = await _dbContext.SupportCases.Include(x => x.Messages).Include(x => x.Events).FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == supportCaseId, cancellationToken);
        if (supportCase is null) return null;

        var agentId = await SupportKnowledgeContextProvider.SelectSupportAgentAsync(
            _dbContext, companyId, supportCase.AssignedAgentId, cancellationToken);
        var context = await _knowledgeContextProvider.RetrieveAsync(companyId, supportCase.Id, cancellationToken, agentId);
        var lastInbound = supportCase.Messages.Where(x => x.Direction == SupportMessageDirections.Inbound).OrderByDescending(x => x.OccurredUtc).FirstOrDefault();
        var answerability = ResolveAnswerability(supportCase, context, request.ForceReview);
        var confidence = Math.Min(0.92m, Math.Max(0.48m, answerability + 0.08m));
        var composition = await BuildGroundedDraftBodyAsync(companyId, userId, agentId, supportCase, context, lastInbound, cancellationToken);
        if (!composition.UsedAi)
        {
            confidence = Math.Min(confidence, 0.68m);
        }
        var body = composition.Body;
        var sourceJson = BuildSourceReferencesJson(context, agentId);
        var rationale = !composition.UsedAi && context.HasTrustedGrounding
            ? "Approved sources can answer this question, but automated reply generation did not complete. Human review is required."
            : answerability < 0.7m
                ? "Available approved support knowledge is incomplete. Human review is required."
                : context.RationaleSummary;
        var draft = new SupportReplyDraft(Guid.NewGuid(), companyId, supportCase.Id, body, request.Tone ?? "Helpful", confidence, answerability, rationale, sourceJson, null, userId == Guid.Empty ? null : userId);
        _dbContext.SupportReplyDrafts.Add(draft);
        var eventSummary = !composition.UsedAi && context.HasTrustedGrounding
            ? "Reply composition failed after approved knowledge was retrieved; human review is required."
            : answerability < 0.7m
                ? "Reply draft needs review because source confidence is low."
                : "Reply draft created from retrieved knowledge.";
        _dbContext.SupportCaseEvents.Add(new SupportCaseEvent(Guid.NewGuid(), companyId, supportCase.Id, SupportCaseEventTypes.ReplyDrafted, eventSummary, userId == Guid.Empty ? AuditActorTypes.System : AuditActorTypes.Human, userId == Guid.Empty ? null : userId, DateTime.UtcNow));
        await _dbContext.SaveChangesAsync(cancellationToken);

        if (!context.HasTrustedGrounding || answerability < 0.7m)
        {
            await _knowledgeGaps.CreateOrIncrementAsync(companyId, new CreateSupportKnowledgeGapRequest(
                supportCase.Id,
                draft.Id,
                supportCase.Category,
                supportCase.Subject,
                "Support reply drafting could not find enough approved knowledge or outcome history to answer confidently.",
                context.RationaleSummary), cancellationToken);
        }

        await _audit.WriteAsync(new AuditEventWriteRequest(companyId, userId == Guid.Empty ? AuditActorTypes.System : AuditActorTypes.Human, userId == Guid.Empty ? null : userId, "support.reply.drafted", "support_case", supportCase.Id.ToString("D"), AuditEventOutcomes.Succeeded, draft.RationaleSummary, ["support", "knowledge"], DataSourcesUsed: context.Sources.Select(x => new AuditDataSourceUsed(x.Type, x.EntityId?.ToString("D") ?? supportCase.Id.ToString("D"), x.Label, x.Excerpt)).ToList()), cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return await ProjectDraftAsync(companyId, draft, cancellationToken);
    }

    private static decimal ResolveAnswerability(SupportCase supportCase, SupportKnowledgeContext context, bool forceReview)
    {
        if (forceReview) return 0.62m;
        if (!context.HasTrustedGrounding) return 0.45m;
        if (supportCase.Category is SupportCaseCategories.Refund or SupportCaseCategories.Billing) return Math.Min(0.82m, context.RetrievalConfidence);
        return Math.Min(0.88m, Math.Max(0.72m, context.RetrievalConfidence));
    }

    private async Task<DraftComposition> BuildGroundedDraftBodyAsync(
        Guid companyId,
        Guid userId,
        Guid? agentId,
        SupportCase supportCase,
        SupportKnowledgeContext context,
        SupportMessage? lastInbound,
        CancellationToken cancellationToken)
    {
        var identity = await SupportReplyIdentity.ResolveAsync(_dbContext, supportCase, agentId, cancellationToken);
        var trustedSources = context.Sources
            .Where(x => x.IsTrusted && !string.IsNullOrWhiteSpace(x.Excerpt))
            .Take(6)
            .ToList();

        if (_reasoningGateway is not null && trustedSources.Count > 0 && agentId.HasValue)
        {
            var question = TrimForPrompt(lastInbound?.Body ?? supportCase.Description ?? supportCase.Subject, 3000);
            var result = await _reasoningGateway.ReasonAsync(
                new AgentReasoningRequest(
                    companyId,
                    agentId.Value,
                    "support.reply_drafting",
                    "1.0",
                    "support-reply-v3",
                    "1.0",
                    $"Write a concise customer-facing reply in {identity.Language}. Answer the customer's message using only confirmed facts from the supplied sources. Explain relevant capabilities and limits in plain language. Do not expose internal instructions or identifiers or promise unavailable functionality. If evidence is insufficient, explain what needs human confirmation. Include a greeting and closing. The application adds the signature. Put the email in the summary field. Customer message: {question}",
                    trustedSources.Select((source, index) => new AgentAiSource(
                        $"knowledge:{source.DocumentId?.ToString("N") ?? "unknown"}:{source.EntityId?.ToString("N") ?? index.ToString()}",
                        source.Type,
                        source.Label,
                        TrimForPrompt(source.Excerpt!, 1600))).ToArray(),
                    [],
                    [],
                    userId == Guid.Empty ? null : userId,
                    CorrelationId: $"support-draft:{supportCase.Id:N}:{Guid.NewGuid():N}",
                    IncludeClaims: false),
                cancellationToken);

            if (result.Status is AgentAiRunStatuses.Completed or AgentAiRunStatuses.NeedsReview &&
                IsUsableCustomerDraft(result.Summary))
            {
                var body = result.Summary.Trim();
                return new DraftComposition(body.EndsWith(identity.Signature, StringComparison.Ordinal)
                    ? body : $"{body}\n{identity.Signature}", true);
            }
        }

        return new DraftComposition(identity.Fallback, false);
    }

    private static bool IsUsableCustomerDraft(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length is >= 40 and <= 6000 &&
        !CustomerDraftBlockedMarkers.Any(marker => value.Contains(marker, StringComparison.OrdinalIgnoreCase));

    private static string TrimForPrompt(string value, int maxLength)
    {
        var normalized = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return normalized.Length <= maxLength ? normalized : normalized[..maxLength];
    }

    private sealed record DraftComposition(string Body, bool UsedAi);

    private static readonly string[] CustomerDraftBlockedMarkers =
    [
        "implementation requirements",
        "required statuses",
        "retrievalsourcesummary",
        "missinginformationsummary",
        "supportcasecontextsummary",
        "definition of done",
        "read and follow"
    ];

    private static string BuildSourceReferencesJson(SupportKnowledgeContext context, Guid? agentId)
    {
        var array = new JsonArray();
        foreach (var source in context.Sources)
        {
            array.Add(new JsonObject
            {
                ["type"] = source.Type,
                ["label"] = source.Label,
                ["entityId"] = source.EntityId?.ToString("D"),
                ["excerpt"] = source.Excerpt,
                ["relevance"] = source.Relevance,
                ["trusted"] = source.IsTrusted,
                ["documentId"] = source.DocumentId?.ToString("D"),
                ["sourceReference"] = source.SourceReference,
                ["agentId"] = source.Type == "knowledge_chunk" ? agentId?.ToString("D") : null
            });
        }

        return array.ToJsonString();
    }
    public async Task<IReadOnlyList<SupportReplyDraftDto>> ListDraftsAsync(Guid companyId, Guid supportCaseId, CancellationToken cancellationToken)
    {
        var drafts = await _dbContext.SupportReplyDrafts.AsNoTracking().Where(x => x.CompanyId == companyId && x.SupportCaseId == supportCaseId)
            .OrderByDescending(x => x.CreatedUtc).ToListAsync(cancellationToken);
        var result = new List<SupportReplyDraftDto>();
        foreach (var draft in drafts) result.Add(await ProjectDraftAsync(companyId, draft, cancellationToken));
        return result;
    }
    private async Task<SupportReplyDraftDto> ProjectDraftAsync(Guid companyId, SupportReplyDraft draft, CancellationToken cancellationToken)
    {
        var dto = SupportCaseService.MapDraft(draft);
        return _sourceAccess is null ? dto : dto with { SourceReferencesJson = await _sourceAccess.FilterAsync(companyId, dto.SourceReferencesJson, cancellationToken) };
    }

    public async Task<SupportReplyDraftDto?> EditDraftAsync(Guid companyId, Guid userId, Guid draftId, EditSupportReplyDraftRequest request, CancellationToken cancellationToken)
    {
        var draft = await _dbContext.SupportReplyDrafts.FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == draftId, cancellationToken);
        if (draft is null) return null;
        draft.Edit(request.DraftBody, request.Tone);
        await _audit.WriteAsync(new AuditEventWriteRequest(companyId, AuditActorTypes.Human, userId, "support.reply.edited", "support_reply_draft", draft.Id.ToString("D"), AuditEventOutcomes.Succeeded, "Support reply draft edited.", ["support"]), cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return await ProjectDraftAsync(companyId, draft, cancellationToken);
    }

    public async Task<SupportReplyDraftDto?> ApproveDraftAsync(Guid companyId, Guid userId, Guid draftId, SupportActionRequest request, CancellationToken cancellationToken)
    {
        var draft = await _dbContext.SupportReplyDrafts.FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == draftId, cancellationToken);
        if (draft is null) return null;
        var supportCase = await _dbContext.SupportCases.AsNoTracking().FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == draft.SupportCaseId, cancellationToken);
        if (supportCase is null) return null;
        var safety = await EvaluateAndRecordSafetyAsync(companyId, draft, supportCase.Id, cancellationToken);
        if (safety.Decision != "allow")
        {
            await _audit.WriteAsync(new AuditEventWriteRequest(companyId, AuditActorTypes.Human, userId, "support.reply.approval_blocked", "support_reply_draft", draft.Id.ToString("D"), AuditEventOutcomes.Blocked, string.Join(" ", safety.Explanations), ["support", "safety"], Metadata: new Dictionary<string, string?> { ["policyVersion"] = safety.PolicyVersion, ["decision"] = safety.Decision }), cancellationToken);
            await _dbContext.SaveChangesAsync(cancellationToken);
            throw new InvalidOperationException("This reply needs changes before it can be approved: " + string.Join(" ", safety.Explanations));
        }
        if (string.Equals(supportCase.Source, "Discord", StringComparison.OrdinalIgnoreCase) && draft.DraftBody.Length > 2000)
            throw new InvalidOperationException("Discord replies must contain at most 2,000 characters. Shorten the draft before approval.");
        await RecordApprovalAsync(draft, userId, request.Note, cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return await ProjectDraftAsync(companyId, draft, cancellationToken);
    }

    private Task RecordApprovalAsync(SupportReplyDraft draft, Guid userId, string? note, CancellationToken cancellationToken)
    {
        draft.Approve(userId);
        return _audit.WriteAsync(new AuditEventWriteRequest(draft.CompanyId, AuditActorTypes.Human, userId, "support.reply.approved", "support_reply_draft", draft.Id.ToString("D"), AuditEventOutcomes.Approved, note ?? "Support reply approved.", ["support"]), cancellationToken);
    }

    public async Task<SupportReplyDraftDto?> RejectDraftAsync(Guid companyId, Guid userId, Guid draftId, SupportActionRequest request, CancellationToken cancellationToken)
    {
        var draft = await _dbContext.SupportReplyDrafts.FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == draftId, cancellationToken);
        if (draft is null) return null;
        draft.Reject();
        await _audit.WriteAsync(new AuditEventWriteRequest(companyId, AuditActorTypes.Human, userId, "support.reply.rejected", "support_reply_draft", draft.Id.ToString("D"), AuditEventOutcomes.Rejected, request.Note ?? "Support reply rejected.", ["support"]), cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return await ProjectDraftAsync(companyId, draft, cancellationToken);
    }

    public Task<SupportCaseDetailResponse?> SendDraftAsync(Guid companyId, Guid userId, Guid draftId, SendSupportReplyDraftRequest request, CancellationToken cancellationToken) =>
        SendDraftCoreAsync(companyId, userId, draftId, request, null, cancellationToken);

    public Task<SupportCaseDetailResponse?> ApproveAndSendDraftAsync(Guid companyId, Guid userId, Guid draftId,
        ApproveAndSendSupportReplyDraftRequest request, CancellationToken cancellationToken) =>
        _dbContext.Database.CreateExecutionStrategy().ExecuteAsync(token =>
        {
            // On a database retry, read the current draft and discard the failed attempt's tracked changes.
            _dbContext.ChangeTracker.Clear();
            return SendDraftCoreAsync(companyId, userId, draftId, request.Delivery with { Autonomous = false },
                request.ReviewedDraftUpdatedUtc, token);
        }, cancellationToken);

    private async Task<SupportCaseDetailResponse?> SendDraftCoreAsync(Guid companyId, Guid userId, Guid draftId,
        SendSupportReplyDraftRequest request, DateTime? reviewedDraftUpdatedUtc, CancellationToken cancellationToken)
    {
        var approve = reviewedDraftUpdatedUtc.HasValue;
        if (approve && _outboxEnqueuer is null)
            throw new SupportReplyDraftSubmissionException("support.reply.queue_unavailable", "Reply delivery is unavailable. Try again once the delivery queue is available.");

        await using var reviewTransaction = approve
            ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            : null;
        if (reviewTransaction is not null && _dbContext.Database.IsSqlServer())
            await LockDraftSubmissionAsync(companyId, draftId, cancellationToken);

        var draft = await _dbContext.SupportReplyDrafts.FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == draftId, cancellationToken);
        if (draft is null) return null;
        var supportCase = await _dbContext.SupportCases.Include(x => x.Messages).Include(x => x.Events).FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == draft.SupportCaseId, cancellationToken);
        if (supportCase is null) return null;
        var idempotencyKey = $"support:{companyId:N}:{supportCase.Id:N}:{draft.Id:N}";
        if (approve)
        {
            // An acknowledged or retried submission returns the existing delivery without approving it again.
            if (draft.Status == SupportReplyDraftStatuses.Approved &&
                (draft.SentUtc.HasValue || await _dbContext.CompanyOutboxMessages.AnyAsync(x => x.CompanyId == companyId &&
                    x.Topic == CompanyOutboxTopics.SupportReplyDeliveryRequested && x.IdempotencyKey == idempotencyKey, cancellationToken)))
                return await new SupportCaseService(_dbContext, _audit).GetCaseAsync(companyId, supportCase.Id, cancellationToken);

            if (draft.UpdatedUtc != reviewedDraftUpdatedUtc ||
                draft.Status is not (SupportReplyDraftStatuses.Draft or SupportReplyDraftStatuses.NeedsReview) || draft.SentUtc.HasValue)
                throw new SupportReplyDraftSubmissionException("support.reply.draft_changed", "This reply draft has changed. Reload the case and review the current draft before sending.");
        }

        var safety = await EvaluateAndRecordSafetyAsync(companyId, draft, supportCase.Id, cancellationToken);
        if (safety.Decision != "allow")
        {
            await _audit.WriteAsync(new AuditEventWriteRequest(companyId, request.Autonomous ? AuditActorTypes.Agent : AuditActorTypes.Human, request.Autonomous ? null : userId, "support.reply.send_blocked", "support_reply_draft", draft.Id.ToString("D"), AuditEventOutcomes.Blocked, string.Join(" ", safety.Explanations), ["support", "safety"], Metadata: new Dictionary<string, string?> { ["policyVersion"] = safety.PolicyVersion, ["decision"] = safety.Decision }), cancellationToken);
            await _dbContext.SaveChangesAsync(cancellationToken);
            if (reviewTransaction is not null)
                await reviewTransaction.CommitAsync(cancellationToken);
            throw new InvalidOperationException("This reply needs changes before it can be sent: " + string.Join(" ", safety.Explanations));
        }
        if (request.Autonomous && !SupportAutomaticReplyEligibility.Allows(supportCase,draft))
        {
            await _audit.WriteAsync(new AuditEventWriteRequest(companyId, AuditActorTypes.Human, userId, "support.reply.send_blocked", "support_reply_draft", draft.Id.ToString("D"), AuditEventOutcomes.Blocked, "Support reply requires review before sending.", ["support"]), cancellationToken);
            throw new InvalidOperationException("This reply requires review before it can be sent.");
        }
        if (!request.Autonomous && !approve && draft.Status != SupportReplyDraftStatuses.Approved)
        {
            throw new InvalidOperationException("Only approved support reply drafts can be sent.");
        }

        var latestInbound = supportCase.Messages
            .Where(x => x.Direction == SupportMessageDirections.Inbound)
            .OrderByDescending(x => x.OccurredUtc)
            .FirstOrDefault();
        var discord = string.Equals(supportCase.Source, "Discord", StringComparison.OrdinalIgnoreCase);
        if (supportCase.Messages.Any(m => m.ClaimedCaseId.HasValue && !m.SenderReviewedUtc.HasValue))
            throw new SupportReplyDraftSubmissionException("support.reply.sender_review", "Review the sender before replying to this case.");
        var mailboxId = latestInbound?.MailboxConnectionId ?? request.MailboxConnectionId;
        if (latestInbound?.MailboxConnectionId is Guid originalMailbox && request.MailboxConnectionId is Guid requestedMailbox && originalMailbox != requestedMailbox)
            throw new SupportReplyDraftSubmissionException("support.reply.mailbox_changed", "Reload the case and use its original support mailbox.");
        if (discord && (request.Autonomous || _outboxEnqueuer is null))
            throw new InvalidOperationException("Discord replies require human approval and the durable delivery queue.");
        if (discord && draft.DraftBody.Length > 2000)
            throw new InvalidOperationException("Discord replies must contain at most 2,000 characters.");
        var toEmail = discord ? FirstNonEmpty(latestInbound?.Sender) : FirstNonEmpty(request.ToEmail, latestInbound?.Sender);
        var subject = FirstNonEmpty(request.Subject, supportCase.Subject);
        var originalMessageId = FirstNonEmpty(request.OriginalMessageId, latestInbound?.ProviderMessageId, supportCase.ProviderMessageId, supportCase.CaseNumber);
        var providerThreadId = FirstNonEmptyOrNull(request.ProviderThreadId, latestInbound?.ProviderThreadId, supportCase.ProviderThreadId);
        if (!discord && latestInbound?.MailboxConnectionId is Guid origin)
        {
            if (!supportCase.Messages.Any(m => m.MailboxConnectionId == origin &&
                    m.Direction == SupportMessageDirections.Inbound && string.Equals(m.Sender, toEmail, StringComparison.OrdinalIgnoreCase)))
                throw new SupportReplyDraftSubmissionException("support.reply.recipient_unverified", "Choose a participant from this conversation before sending.");
            originalMessageId = latestInbound.ProviderMessageId ?? originalMessageId;
            providerThreadId = latestInbound.ProviderThreadId;
            if (!subject.Contains(supportCase.CaseNumber, StringComparison.OrdinalIgnoreCase))
                subject = $"[{supportCase.CaseNumber}] {subject}";
        }
        if (_outboxEnqueuer is not null)
        {
            if (approve)
                await RecordApprovalAsync(draft, userId, null, cancellationToken);

            _outboxEnqueuer.Enqueue(
                companyId,
                CompanyOutboxTopics.SupportReplyDeliveryRequested,
                new SupportReplyDeliveryRequestedMessage(
                    companyId,
                    supportCase.Id,
                    draft.Id,
                    userId,
                    request.Autonomous,
                    request.ResolveAfterSend,
                    mailboxId,
                    toEmail,
                    request.ToDisplayName,
                    subject,
                    originalMessageId,
                    providerThreadId,
                    request.InternetMessageId,
                    idempotencyKey,
                    idempotencyKey),
                correlationId: idempotencyKey,
                idempotencyKey: idempotencyKey,
                messageType: nameof(SupportReplyDeliveryRequestedMessage));
            await _audit.WriteAsync(new AuditEventWriteRequest(
                companyId,
                request.Autonomous ? AuditActorTypes.Agent : AuditActorTypes.Human,
                request.Autonomous ? null : userId,
                "support.reply.send_requested",
                "support_reply_draft",
                draft.Id.ToString("D"),
                AuditEventOutcomes.Requested,
                "Support reply delivery was queued.",
                ["support", "mailbox", "outbox"],
                Metadata: new Dictionary<string, string?> { ["idempotencyKey"] = idempotencyKey }), cancellationToken);
            await _dbContext.SaveChangesAsync(cancellationToken);
            if (reviewTransaction is not null)
                await reviewTransaction.CommitAsync(cancellationToken);
            return await new SupportCaseService(_dbContext, _audit).GetCaseAsync(companyId, supportCase.Id, cancellationToken);
        }

        SupportOutboundEmailSendResult sendResult;
        try
        {
            sendResult = await _outboundEmailSender.SendReplyAsync(new SupportOutboundEmailSendRequest(
                companyId,
                supportCase.Id,
                draft.Id,
                mailboxId,
                toEmail,
                request.ToDisplayName,
                subject,
                draft.DraftBody,
                originalMessageId,
                providerThreadId,
                request.InternetMessageId,
                idempotencyKey), cancellationToken);
        }
        catch (MailboxProviderExecutionException ex)
        {
            draft.MarkSendFailed(ex.Message);
            await _audit.WriteAsync(new AuditEventWriteRequest(companyId, request.Autonomous ? AuditActorTypes.Agent : AuditActorTypes.Human, request.Autonomous ? null : userId, "support.reply.send_failed", "support_reply_draft", draft.Id.ToString("D"), AuditEventOutcomes.Failed, ex.Message, ["support", "mailbox"], Metadata: new Dictionary<string, string?> { ["code"] = ex.Code, ["retryable"] = ex.IsRetryable.ToString() }), cancellationToken);
            await _dbContext.SaveChangesAsync(cancellationToken);
            throw;
        }
        catch (Exception ex)
        {
            draft.MarkSendFailed("Support reply could not be sent through the connected mailbox.");
            await _audit.WriteAsync(new AuditEventWriteRequest(companyId, request.Autonomous ? AuditActorTypes.Agent : AuditActorTypes.Human, request.Autonomous ? null : userId, "support.reply.send_failed", "support_reply_draft", draft.Id.ToString("D"), AuditEventOutcomes.Failed, "Support reply could not be sent through the connected mailbox.", ["support", "mailbox"], Metadata: new Dictionary<string, string?> { ["exceptionType"] = ex.GetType().Name }), cancellationToken);
            await _dbContext.SaveChangesAsync(cancellationToken);
            throw;
        }

        var now = DateTime.UtcNow;
        draft.MarkSent(now);
        _dbContext.SupportMessages.Add(new SupportMessage(Guid.NewGuid(), companyId, supportCase.Id, SupportMessageDirections.Outbound, "email", "support", toEmail, draft.DraftBody, now, providerMessageId: sendResult.ProviderMessageId, providerThreadId: sendResult.ProviderThreadId, replyDraftId: draft.Id));
        supportCase.LinkProviderMessage(sendResult.ProviderThreadId, sendResult.ProviderMessageId);
        supportCase.MarkFirstResponseSent(now);
        supportCase.SetStatus(request.ResolveAfterSend ? SupportCaseStatuses.Resolved : SupportCaseStatuses.WaitingForCustomer);
        _dbContext.SupportCaseEvents.Add(new SupportCaseEvent(Guid.NewGuid(), companyId, supportCase.Id, SupportCaseEventTypes.ReplySent, "Support reply sent.", request.Autonomous ? AuditActorTypes.Agent : AuditActorTypes.Human, request.Autonomous ? null : userId, now));
        await _audit.WriteAsync(new AuditEventWriteRequest(companyId, request.Autonomous ? AuditActorTypes.Agent : AuditActorTypes.Human, request.Autonomous ? null : userId, "support.reply.sent", "support_case", supportCase.Id.ToString("D"), AuditEventOutcomes.Succeeded, "Support reply sent through the connected mailbox provider.", ["support", "mailbox"], Metadata: new Dictionary<string, string?> { ["provider"] = sendResult.Provider, ["mailboxConnectionId"] = sendResult.MailboxConnectionId.ToString("D"), ["providerMessageId"] = sendResult.ProviderMessageId, ["providerThreadId"] = sendResult.ProviderThreadId }, DataSourcesUsed: [new AuditDataSourceUsed("support_reply_draft", draft.Id.ToString("D"), "Support reply draft", null)]), cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return await new SupportCaseService(_dbContext, _audit).GetCaseAsync(companyId, supportCase.Id, cancellationToken);
    }

    private async Task LockDraftSubmissionAsync(Guid companyId, Guid draftId, CancellationToken cancellationToken)
    {
        var resource = $"vc:support:reply-submission:{companyId:N}:{draftId:N}";
        try
        {
            // Serialize attempts before they read the draft or take a shared lock on the outbox key.
            await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock @Resource={resource}, @LockMode=N'Exclusive',
                    @LockOwner=N'Transaction', @LockTimeout=10000;
                IF @result < 0 THROW 50001, 'Support reply submission lock unavailable.', 1;
                """, cancellationToken);
        }
        catch (SqlException ex) when (ex.Number == 50001)
        {
            throw new SupportReplyDraftSubmissionException("support.reply.submission_busy", "This reply is being submitted. Reload the case to check delivery before retrying.");
        }
    }

    private static string FirstNonEmpty(params string?[] values) =>
        FirstNonEmptyOrNull(values) ?? throw new SupportValidationException(new Dictionary<string, string[]> { ["transport"] = ["Support reply transport metadata is incomplete."] });

    private static string? FirstNonEmptyOrNull(params string?[] values) =>
        values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))?.Trim();

    private async Task<SupportReplySafetyDecision> EvaluateAndRecordSafetyAsync(Guid companyId, SupportReplyDraft draft, Guid supportCaseId, CancellationToken cancellationToken)
    {
        var decision = await _safetyPolicy.EvaluateAsync(companyId, supportCaseId, draft.DraftBody, draft.SourceReferencesJson, cancellationToken);
        var reasonJson = System.Text.Json.JsonSerializer.Serialize(decision.ReasonCodes);
        draft.RecordSafetyDecision(decision.Decision, reasonJson, decision.PolicyVersion, DateTime.UtcNow);
        return decision;
    }
}
