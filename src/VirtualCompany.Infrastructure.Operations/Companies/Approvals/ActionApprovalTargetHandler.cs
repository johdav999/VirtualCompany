using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Agents;
using VirtualCompany.Infrastructure.Auth;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using static VirtualCompany.Infrastructure.Companies.ApprovalPayloadValues;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class ActionApprovalTargetHandler : IApprovalTargetHandler
{
    private readonly VirtualCompanyDbContext _dbContext;
    private readonly IServiceProvider _serviceProvider;
    private readonly IAuditEventWriter _auditEventWriter;
    private readonly ICompanyOutboxEnqueuer _outboxEnqueuer;
    private readonly ApprovalReviewMaterialHasher _materialHasher;
    public ActionApprovalTargetHandler(VirtualCompanyDbContext dbContext, IServiceProvider serviceProvider, IAuditEventWriter auditEventWriter, ICompanyOutboxEnqueuer outboxEnqueuer, ApprovalReviewMaterialHasher materialHasher)
    {
        _dbContext = dbContext;
        _serviceProvider = serviceProvider;
        _auditEventWriter = auditEventWriter;
        _outboxEnqueuer = outboxEnqueuer;
        _materialHasher = materialHasher;
    }

    public async Task<bool> ExistsAsync(Guid companyId, Guid targetEntityId, CancellationToken cancellationToken) => await _dbContext.ToolExecutionAttempts.AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.Id == targetEntityId, cancellationToken);
    public async Task BindCreatedAsync(ApprovalRequest approval, CancellationToken cancellationToken)
    {
        var attempt = await _dbContext.ToolExecutionAttempts.SingleAsync(x => x.CompanyId == approval.CompanyId && x.Id == approval.TargetEntityId, cancellationToken);
        attempt.MarkAwaitingApproval(approval.Id, approval.PolicyDecision);
    }

    public async Task<object?> GetReviewMaterialAsync(ApprovalRequest approval, CancellationToken ct)
    {
        object? material = null;
        var action = await _dbContext.ToolExecutionAttempts.AsNoTracking().SingleAsync(x => x.CompanyId == approval.CompanyId && x.Id == approval.TargetEntityId, ct);
        if (AgentMailboxApprovalMaterial.IsSend(action.ToolName))
            return AgentMailboxApprovalMaterial.ReviewMaterial(action, await ReadMailboxDraftForReviewAsync(approval, action, ct));
        material = new
        {
            action.ToolName,
            action.ToolVersion,
            action.AgentId,
            action.ActionType,
            action.Scope,
            action.RequestPayload
        };
        return material;
    }

    public async Task<ApprovalTargetReviewDetails> GetReviewDetailsAsync(ApprovalRequest approval, CancellationToken ct)
    {
        var comparisons = new List<ApprovalComparisonDto>();
        var evidence = new List<ApprovalEvidenceDto>();
        var attempt = await _dbContext.ToolExecutionAttempts.AsNoTracking()
            .SingleAsync(x => x.CompanyId == approval.CompanyId && x.Id == approval.TargetEntityId, ct);
        var executionStatus = attempt.Status.ToStorageValue().Replace('_', ' ');
        if (AgentMailboxApprovalMaterial.IsSend(attempt.ToolName))
        {
            if (approval.Status == ApprovalRequestStatus.Approved)
                executionStatus = MailboxToolMessages.Text("Email delivery status is unavailable.", "Leveransstatus för e-postmeddelandet saknas.");
            var draft = await ReadMailboxDraftForReviewAsync(approval, attempt, ct);
            if (draft is not null)
            {
                comparisons.Add(new(MailboxToolMessages.Text("Sender", "Avsändare"), null, draft.SenderEmail, "sender"));
                comparisons.Add(new(MailboxToolMessages.Text("Recipient", "Mottagare"), null, draft.Recipient, "recipient"));
                comparisons.Add(new(MailboxToolMessages.Text("Subject", "Ämne"), null, draft.Subject, "subject"));
                comparisons.Add(new(MailboxToolMessages.Text("Email body", "E-posttext"), null, draft.Body, "body"));
                if (approval.Status == ApprovalRequestStatus.Approved)
                    executionStatus = draft.Status switch
                    {
                        AgentEmailDraftStatus.Queued => MailboxToolMessages.Text("Email delivery queued", "E-postleveransen har köats"),
                        AgentEmailDraftStatus.Sending => MailboxToolMessages.Text("Email delivery in progress", "E-postleverans pågår"),
                        AgentEmailDraftStatus.Accepted => SharedAgentChatMailboxReply.Sent(
                            System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv"),
                        AgentEmailDraftStatus.Failed => MailboxToolMessages.DescribeDeliveryFailure(draft.FailureCode),
                        AgentEmailDraftStatus.ReconciliationRequired => MailboxToolMessages.Text("Verify delivery in the connected mailbox", "Verifiera leveransen i den anslutna postlådan"),
                        _ => executionStatus
                    };
            }
            if (approval.Status == ApprovalRequestStatus.Approved && attempt.Status is ToolExecutionStatus.Failed or ToolExecutionStatus.Denied)
                executionStatus = MailboxToolMessages.DescribeDeliveryFailure(TryReadString(attempt.ResultPayload, "errorCode"));
            return new(comparisons, evidence, executionStatus);
        }
        if (approval.ThresholdContext.ContainsKey(CompanyAgentToolExecutionService.SharedChatMessageKey))
            comparisons.AddRange(attempt.RequestPayload.Select(item => new ApprovalComparisonDto(item.Key, null, item.Value?.ToJsonString())));
        if (approval.Status == ApprovalRequestStatus.Approved && executionStatus == "awaiting approval" && await _dbContext.CompanyOutboxMessages.AnyAsync(x => x.CompanyId == approval.CompanyId && x.Topic == ReviewedTaskPolicyMessage.Topic && x.IdempotencyKey == $"reviewed-task:{approval.Id:N}:{approval.TargetEntityId:N}", ct))
            executionStatus = "Queued for internal execution";
        if (attempt.Status == ToolExecutionStatus.AwaitingApproval && attempt.ResultPayload.ContainsKey(FinanceWorkflowQueuedKey))
            executionStatus = ApprovedQueuedFinanceWorkflowMessage(System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv");
        if (attempt.ToolName == SupplierBillAccountingAgentToolIds.PostApproved)
        {
            if (SupplierBillPostingApprovalQuery.ReadBoundBillId(approval, attempt) is Guid billId)
            {
                var label = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv"
                    ? "Granska godkännandet på leverantörsfakturan"
                    : "Review approval on the supplier bill";
                evidence.Add(new(label,
                    $"/finance/supplier-bills/{billId:D}?companyId={approval.CompanyId:D}&postingApprovalId={approval.Id:D}#supplier-bill-posting-approval"));
            }
            if ((attempt.Status == ToolExecutionStatus.AwaitingApproval ||
                 attempt.DenialReason == SupplierBillAccountingReasonCodes.ApprovalRequired) &&
                !FinanceApprovalContinuationBinding.HasApprovedSupplierBillPostingTarget(
                    approval.ThresholdContext.GetValueOrDefault("approvalBinding") as JsonObject))
                executionStatus = CompanyAgentToolExecutionService.SupplierBillPostingBlockedMessage(
                    System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv");
            else if (attempt.Status == ToolExecutionStatus.AwaitingApproval && attempt.ResultPayload.ContainsKey(SupplierBillPostingQueuedKey))
                executionStatus = QueuedSupplierBillPostingMessage();
        }
        return new(comparisons, evidence, executionStatus);
    }

    private async Task<AgentEmailDraftView?> ReadMailboxDraftForReviewAsync(ApprovalRequest approval,
        ToolExecutionAttempt attempt, CancellationToken ct)
    {
        var drafts = _serviceProvider.GetService<IAgentEmailDraftService>();
        if (drafts is null)
            return null;
        try
        {
            return await AgentMailboxApprovalMaterial.RequireCurrentVersionAsync(drafts, approval.CompanyId,
                approval.RequestedByUserId, attempt.RequestPayload, ct);
        }
        catch (Exception ex) when (ex is AgentEmailDraftException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task<ApprovalTargetStateTransition?> ApplyDecisionAsync(ApprovalRequest approval, CancellationToken cancellationToken)
    {
        if (approval.Status == ApprovalRequestStatus.Pending)
            return null;
        var transition = await ApplyDecisionCoreAsync(approval, cancellationToken);
        await ReconcileReviewedTaskPolicyAsync(approval, cancellationToken);
        return transition;
    }

    private async Task<bool> CanContinueSharedChatAsync(ApprovalRequest approval, ToolExecutionAttempt attempt,
        Guid messageId, CancellationToken ct)
    {
        if (attempt.Id != CompanySharedAgentChatService.ChatId("tool-execution", approval.CompanyId, messageId))
            return false;
        var executor = _serviceProvider.GetRequiredService<CompanyAgentToolExecutionService>();
        var originalActor = await executor.ResolveSharedChatActorAsync(approval.CompanyId, attempt.AgentId, messageId, ct);
        if (!originalActor.HasValue || originalActor.Value != approval.RequestedByUserId)
            return false;
        if (await executor.IsSharedChatToolExplicitlyDeniedAsync(approval.CompanyId, attempt.AgentId,
            attempt.ToolName, attempt.ActionType.ToStorageValue(), ct))
            return false;
        var authority = await _serviceProvider.GetRequiredService<IAgentEffectiveAuthorityResolver>()
            .ResolveAsync(approval.CompanyId, attempt.AgentId, ct);
        return authority.Find(attempt.ToolName, attempt.ActionType, attempt.Scope)?.IsUsable == true &&
            string.Equals(authority.AuthorityVersion, TryReadString(approval.ThresholdContext, "effectiveAuthorityVersion"), StringComparison.Ordinal) &&
            string.Equals(authority.AuthorityHash, TryReadString(approval.ThresholdContext, "effectiveAuthorityHash"), StringComparison.Ordinal);
    }

    private async Task<ApprovalTargetStateTransition?> ApplyDecisionCoreAsync(ApprovalRequest approval, CancellationToken cancellationToken,
        bool runQueuedSupplierBillPosting = false, bool runQueuedFinanceWorkflow = false)
    {
        var attempt = await _dbContext.ToolExecutionAttempts.SingleAsync(x => x.CompanyId == approval.CompanyId && x.Id == approval.TargetEntityId, cancellationToken);
        var previousStatus = attempt.Status.ToStorageValue();
        if (!approval.CanExecuteGuardedAction)
        {
            var blockedDecision = BuildBlockedApprovalPolicyDecision(approval);
            var resultPayload = BuildBlockedApprovalResultPayload(approval, attempt);
            if (approval.Status == ApprovalRequestStatus.Rejected)
            {
                attempt.MarkRejected(blockedDecision, resultPayload, denialReason: PolicyDecisionReasonCodes.ApprovalRejected);
                return ApprovalTargetStateTransition.ForAction(attempt.Id, previousStatus, attempt.Status.ToStorageValue());
            }

            attempt.MarkDenied(blockedDecision, resultPayload, denialReason: approval.ExecutionBlockReasonCode);
            return ApprovalTargetStateTransition.ForAction(attempt.Id, previousStatus, attempt.Status.ToStorageValue());
        }

        if (approval.Status == ApprovalRequestStatus.Approved)
        {
            var policyDecision = BuildApprovedApprovalPolicyDecision(approval);
            var fromChat = Guid.TryParse(TryReadString(approval.ThresholdContext, CompanyAgentToolExecutionService.SharedChatMessageKey), out var chatMessageId);
            var mailboxSend = AgentMailboxApprovalMaterial.IsSend(attempt.ToolName);
            var supplierBillPosting = attempt.ToolName == SupplierBillAccountingAgentToolIds.PostApproved;
            var deferredFinanceWorkflow = IsDeferredFinanceWorkflow(attempt.ToolName);
            if ((fromChat || mailboxSend || supplierBillPosting || deferredFinanceWorkflow) && attempt.Status != ToolExecutionStatus.AwaitingApproval)
                return null;
            if (fromChat && !await CanContinueSharedChatAsync(approval, attempt, chatMessageId, cancellationToken))
            {
                approval.MarkStale("The chat requester or tool permissions changed after the request was submitted.");
                var denied = ToolExecutionResult.Failed(attempt.ToolName, attempt.ActionType,
                    ToolExecutionStatus.Denied.ToStorageValue(), AgentAuthorityReasonCodes.Stale,
                    "The chat requester or tool permissions changed. Submit a new request for review.");
                attempt.MarkDenied(policyDecision, denied.ToStructuredPayload(), denialReason: AgentAuthorityReasonCodes.Stale);
                return ApprovalTargetStateTransition.ForAction(attempt.Id, previousStatus, attempt.Status.ToStorageValue());
            }
            if (mailboxSend)
            {
                var authority = await _serviceProvider.GetRequiredService<IAgentEffectiveAuthorityResolver>()
                    .ResolveAsync(approval.CompanyId, attempt.AgentId, cancellationToken);
                var draft = await ReadMailboxDraftForReviewAsync(approval, attempt, cancellationToken);
                var original = TryReadString(approval.DecisionChain, "reviewMaterialHash");
                if (authority.Find(attempt.ToolName, attempt.ActionType, attempt.Scope)?.IsUsable != true ||
                    draft is null || string.IsNullOrWhiteSpace(original) || original != ApprovalReviewMaterialHasher.ComputeHash(
                        approval, AgentMailboxApprovalMaterial.ReviewMaterial(attempt, draft)))
                {
                    var explanation = MailboxToolMessages.Text("The email draft or permissions changed. Review a new send request.",
                        "E-postutkastet eller behörigheten har ändrats. Granska en ny begäran om utskick.");
                    approval.MarkStale(explanation);
                    var denied = ToolExecutionResult.Failed(attempt.ToolName, attempt.ActionType,
                        ToolExecutionStatus.Denied.ToStorageValue(), "mailbox_email_draft_stale", explanation);
                    attempt.MarkDenied(policyDecision, denied.ToStructuredPayload(), denialReason: denied.ErrorCode);
                    return ApprovalTargetStateTransition.ForAction(attempt.Id, previousStatus, attempt.Status.ToStorageValue());
                }
            }
            if (supplierBillPosting && !FinanceApprovalContinuationBinding.HasApprovedSupplierBillPostingTarget(
                    approval.ThresholdContext.GetValueOrDefault("approvalBinding") as JsonObject))
            {
                var explanation = CompanyAgentToolExecutionService.SupplierBillPostingBlockedMessage(
                    System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv");
                approval.MarkStale(explanation);
                var blocked = ToolExecutionResult.Failed(attempt.ToolName, attempt.ActionType,
                    ToolExecutionStatus.Denied.ToStorageValue(), SupplierBillAccountingReasonCodes.ApprovalRequired, explanation);
                attempt.MarkDenied(BuildBlockedApprovalPolicyDecision(approval), blocked.ToStructuredPayload(),
                    denialReason: blocked.ErrorCode);
                return ApprovalTargetStateTransition.ForAction(attempt.Id, previousStatus, attempt.Status.ToStorageValue());
            }
            if (supplierBillPosting && !runQueuedSupplierBillPosting)
            {
                _outboxEnqueuer.Enqueue(approval.CompanyId, ApprovedSupplierBillPosting.Topic,
                    new ApprovedSupplierBillPosting(approval.CompanyId, approval.Id, attempt.Id),
                    correlationId: attempt.CorrelationId, idempotencyKey: $"supplier-bill-posting:{approval.Id:N}:{attempt.Id:N}");
                attempt.ResultPayload[SupplierBillPostingQueuedKey] = JsonValue.Create(true);
                return ApprovalTargetStateTransition.ForAction(attempt.Id, previousStatus, attempt.Status.ToStorageValue());
            }
            if (deferredFinanceWorkflow && !runQueuedFinanceWorkflow)
            {
                _outboxEnqueuer.Enqueue(approval.CompanyId, ApprovedFinanceWorkflowCommand.Topic,
                    new ApprovedFinanceWorkflowCommand(approval.CompanyId, approval.Id, attempt.Id),
                    correlationId: attempt.CorrelationId, idempotencyKey: $"finance-workflow:{approval.Id:N}:{attempt.Id:N}");
                attempt.ResultPayload[FinanceWorkflowQueuedKey] = JsonValue.Create(true);
                return ApprovalTargetStateTransition.ForAction(attempt.Id, previousStatus, attempt.Status.ToStorageValue());
            }

            var workflowRequiresApproval = supplierBillPosting || deferredFinanceWorkflow;
            using var chatActor = fromChat || workflowRequiresApproval
                ? _serviceProvider.GetRequiredService<PersistedCompanyActorScope>().Begin(approval.CompanyId, approval.RequestedByUserId)
                : null;
            var retainedTask = attempt.TaskId.HasValue ? await _dbContext.WorkTasks.SingleOrDefaultAsync(x => x.CompanyId == approval.CompanyId && x.Id == attempt.TaskId, cancellationToken) : null;
            if (retainedTask is not null && TaskTypePolicyCatalogue.All.Any(x => !x.Finance && x.Code == retainedTask.Type && x.ToolName == attempt.ToolName) && retainedTask.InputPayload.ContainsKey("taskPolicyVersion"))
            {
                _outboxEnqueuer.Enqueue(approval.CompanyId, ReviewedTaskPolicyMessage.Topic, new ReviewedTaskPolicyMessage(approval.CompanyId, approval.Id, attempt.Id), correlationId: attempt.CorrelationId, idempotencyKey: $"reviewed-task:{approval.Id:N}:{attempt.Id:N}");
                attempt.ResultPayload["approvedInternalWorkQueued"] = JsonValue.Create(true);
                var queuedOutput = CloneNodes(retainedTask.OutputPayload);
                queuedOutput["reviewedActionQueue"] = new JsonObject
                {
                    ["approvalId"] = approval.Id.ToString("D"),
                    ["attemptId"] = attempt.Id.ToString("D")
                };
                retainedTask.UpdateStatus(WorkTaskStatus.New, queuedOutput, "The reviewed internal action is queued. Current policy and execution controls must pass before execution.");
                return ApprovalTargetStateTransition.ForAction(attempt.Id, previousStatus, attempt.Status.ToStorageValue());
            }

            FinanceAgentAuthorizationDecisionDto? actorAuthorization = null;
            if (IsFinanceToolAttempt(attempt))
            {
                var authorityResolver = _serviceProvider.GetRequiredService<IAgentEffectiveAuthorityResolver>();
                var currentAuthority = await authorityResolver.ResolveAsync(approval.CompanyId, attempt.AgentId, cancellationToken);
                var continuationValidation = await RevalidateFinanceContinuationAsync(approval, attempt, currentAuthority, cancellationToken);
                if (!continuationValidation.IsValid)
                {
                    approval.MarkStale(continuationValidation.Explanation);
                    policyDecision["outcome"] = PolicyDecisionOutcomeValues.Deny;
                    policyDecision["approvalStatus"] = ApprovalRequestStatus.Stale.ToStorageValue();
                    policyDecision["reasonCode"] = continuationValidation.ReasonCode;
                    policyDecision["continuationValidation"] = continuationValidation.Evidence;
                    var staleResult = ToolExecutionResult.Failed(attempt.ToolName, attempt.ActionType, ToolExecutionStatus.Denied.ToStorageValue(), continuationValidation.ReasonCode, continuationValidation.Explanation, metadata: new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase) { ["approvalRequestId"] = approval.Id, ["executionId"] = attempt.Id, ["continuationValidation"] = continuationValidation.Evidence.DeepClone() });
                    attempt.MarkDenied(policyDecision, staleResult.ToStructuredPayload(), denialReason: continuationValidation.ReasonCode);
                    return ApprovalTargetStateTransition.ForAction(attempt.Id, previousStatus, attempt.Status.ToStorageValue());
                }

                var approvedAuthorityVersion = TryReadString(approval.ThresholdContext, "effectiveAuthorityVersion");
                var approvedAuthorityHash = TryReadString(approval.ThresholdContext, "effectiveAuthorityHash");
                if (string.IsNullOrWhiteSpace(approvedAuthorityHash) || !string.Equals(approvedAuthorityVersion, currentAuthority.AuthorityVersion, StringComparison.Ordinal) || !string.Equals(approvedAuthorityHash, currentAuthority.AuthorityHash, StringComparison.Ordinal))
                {
                    policyDecision["effectiveAuthorityVersion"] = currentAuthority.AuthorityVersion;
                    policyDecision["effectiveAuthorityHash"] = currentAuthority.AuthorityHash;
                    policyDecision["reasonCode"] = AgentAuthorityReasonCodes.Stale;
                    var staleResult = ToolExecutionResult.Failed(attempt.ToolName, attempt.ActionType, ToolExecutionStatus.Denied.ToStorageValue(), AgentAuthorityReasonCodes.Stale, "Agent permissions changed after approval was requested. Create and review a new request.", metadata: new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase) { ["effectiveAuthorityVersion"] = JsonValue.Create(currentAuthority.AuthorityVersion), ["effectiveAuthorityHash"] = JsonValue.Create(currentAuthority.AuthorityHash), ["approvedAuthorityVersion"] = approvedAuthorityVersion is null ? null : JsonValue.Create(approvedAuthorityVersion), ["approvedAuthorityHash"] = approvedAuthorityHash is null ? null : JsonValue.Create(approvedAuthorityHash) });
                    attempt.MarkDenied(policyDecision, staleResult.ToStructuredPayload(), denialReason: AgentAuthorityReasonCodes.Stale);
                    return ApprovalTargetStateTransition.ForAction(attempt.Id, previousStatus, attempt.Status.ToStorageValue());
                }

                var approvalBinding = approval.ThresholdContext["approvalBinding"] as JsonObject;
                var delegationAuthorityId = approvalBinding is null ? null : FinanceApprovalContinuationBinding.ReadBindingGuid(approvalBinding, "delegationAuthorityId");
                var financeAuthorization = _serviceProvider.GetRequiredService<IFinanceAgentAuthorizationService>();
                actorAuthorization = await financeAuthorization.AuthorizeAsync(new FinanceAgentAuthorizationRequest(approval.CompanyId, attempt.AgentId, attempt.Id, attempt.ToolName, attempt.ActionType, attempt.Scope, attempt.WorkflowInstanceId, attempt.CorrelationId, ActorUserId: delegationAuthorityId.HasValue ? null : approval.RequestedByUserId, DelegationAuthorityId: delegationAuthorityId, IsApprovedContinuation: true), cancellationToken);
                policyDecision["actorAuthorization"] = JsonSerializer.SerializeToNode(actorAuthorization);
                await WriteFinanceAuthorizationAuditAsync(actorAuthorization, attempt.CorrelationId, cancellationToken);
                if (!actorAuthorization.IsAllowed)
                {
                    var deniedResult = ToolExecutionResult.Failed(attempt.ToolName, attempt.ActionType, ToolExecutionStatus.Denied.ToStorageValue(), "finance_actor_unauthorized", "This Finance action is not available for the originating actor.", metadata: new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase) { ["authorizationReasonCode"] = JsonValue.Create(actorAuthorization.ReasonCode), ["authorizationPolicyVersion"] = JsonValue.Create(actorAuthorization.PolicyVersion), ["executionId"] = JsonValue.Create(attempt.Id) });
                    attempt.MarkDenied(policyDecision, deniedResult.ToStructuredPayload(), denialReason: actorAuthorization.ReasonCode);
                    return ApprovalTargetStateTransition.ForAction(attempt.Id, previousStatus, attempt.Status.ToStorageValue());
                }
            }

            // Owning workflows can clear tracking and manage their own transaction.
            await using var executorScope = deferredFinanceWorkflow ? _serviceProvider.CreateAsyncScope() : (AsyncServiceScope?)null;
            var executionServices = executorScope?.ServiceProvider ?? _serviceProvider;
            using var executionActor = deferredFinanceWorkflow
                ? executionServices.GetRequiredService<PersistedCompanyActorScope>().Begin(approval.CompanyId, actorAuthorization?.ActorId ?? approval.RequestedByUserId)
                : null;
            var companyToolExecutor = executionServices.GetRequiredService<ICompanyToolExecutor>();
            var result = await companyToolExecutor.ExecuteAsync(new ToolExecutionRequest(approval.CompanyId, attempt.AgentId, attempt.ToolName, attempt.ActionType, attempt.Scope, CloneNodes(attempt.RequestPayload), attempt.TaskId, attempt.WorkflowInstanceId, attempt.CorrelationId, attempt.Id, attempt.ToolVersion, actorAuthorization?.ActorId ?? approval.RequestedByUserId,
                ApprovedRequestId: mailboxSend || workflowRequiresApproval
                    ? approval.Id : null), cancellationToken);
            if (string.Equals(result.Status, ToolExecutionStatus.Denied.ToStorageValue(), StringComparison.OrdinalIgnoreCase))
            {
                attempt.MarkDenied(policyDecision, result.ToStructuredPayload());
                return ApprovalTargetStateTransition.ForAction(attempt.Id, previousStatus, attempt.Status.ToStorageValue());
            }

            if (IsAmbiguousProviderResult(result))
            {
                attempt.MarkReconciliationRequired(policyDecision, result.ToStructuredPayload(), result.ErrorCode ?? "ambiguous_provider_outcome");
                return ApprovalTargetStateTransition.ForAction(attempt.Id, previousStatus, attempt.Status.ToStorageValue());
            }

            if (!result.Success)
            {
                attempt.MarkFailed(policyDecision, result.ToStructuredPayload());
                return ApprovalTargetStateTransition.ForAction(attempt.Id, previousStatus, attempt.Status.ToStorageValue());
            }

            attempt.MarkExecuted(policyDecision, result.ToStructuredPayload());
            return ApprovalTargetStateTransition.ForAction(attempt.Id, previousStatus, attempt.Status.ToStorageValue());
        }

        return null;
    }
}
