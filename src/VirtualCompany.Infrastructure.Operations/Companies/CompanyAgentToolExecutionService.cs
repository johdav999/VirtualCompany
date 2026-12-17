using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Chat;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Workflows;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Auth;
using VirtualCompany.Infrastructure.Observability;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class CompanyAgentToolExecutionService : IAgentToolExecutionService, IFinanceDurableToolExecutionService, IAgentToolPolicyPreviewService, IDurableTaskToolExecutionService
{
    internal const string SharedChatMessageKey = "sharedChatMessageId";

    internal async Task ExecuteSharedChatToolAsync(Guid companyId, Guid agentId, Guid messageId,
        ExecuteAgentToolCommand command, CancellationToken ct, SharedAgentChatTools.Stage stage = SharedAgentChatTools.Stage.Primary)
    {
        var actor = await ResolveSharedChatActorAsync(companyId, agentId, messageId, ct)
            ?? throw new UnauthorizedAccessException("The originating chat membership or recipient is unavailable.");
        using var origin = _persistedActor.Begin(companyId, actor);
        await ExecuteCoreAsync(companyId, agentId, command, actor, ct, messageId, stage);
    }

    internal async Task<Guid?> ResolveSharedChatActorAsync(Guid companyId, Guid agentId, Guid messageId, CancellationToken ct)
    {
        var message = await CompanySharedAgentChatService.ChannelMessages(_dbContext, companyId)
            .SingleOrDefaultAsync(row => row.Id == messageId && row.SenderType == ChatSenderTypes.User, ct);
        if (message?.SenderId is not Guid actorId ||
            CompanySharedAgentChatService.Recipient(message) is Guid recipient && recipient != agentId)
            return null;

        using var origin = _persistedActor.Begin(companyId, actorId);
        var membership = await _companyMembershipContextResolver.ResolveAsync(companyId, ct);
        return membership is { Status: CompanyMembershipStatus.Active } && membership.UserId == actorId ? actorId : null;
    }

    // The explanation uses the executor's existing profile, permission adapters, actor checks and
    // guardrail. No execution attempt, approval, audit write or provider call is created by this read.
    public async Task<AgentToolPolicyPreviewDto> PreviewAsync(Guid companyId, Guid agentId, CancellationToken token)
    {
        await RequireMembershipAsync(companyId, token);
        var profile = await _agentRuntimeProfileResolver.GetCurrentProfileAsync(companyId, agentId, token);
        var authority = await _effectiveAuthorityResolver.ResolveAsync(companyId, agentId, token);
        var (permissions, scopes) = ResolvePolicyBoundaries(profile, authority);
        var checks = new Dictionary<string, AuthorityCheckDto>(StringComparer.OrdinalIgnoreCase);
        foreach (var tool in authority.Tools)
        {
            if (!tool.IsUsable)
            {
                checks[tool.ToolName] = new("Agent capability", tool.State, tool.ReasonCode, tool.Explanation, false);
                continue;
            }
            var action = ToolActionTypeValues.Parse(tool.ActionType);
            if (IsFinanceTool(tool.ToolName))
            {
                var actor = await _financeAgentAuthorizationService.AuthorizeAsync(new(companyId, agentId,
                    Guid.Empty, tool.ToolName, action, tool.Scope, null, "authority-explanation"), token);
                if (!actor.IsAllowed)
                {
                    checks[tool.ToolName] = new("Current actor", AgentCapabilityStates.PermissionDenied, actor.ReasonCode, actor.Explanation, false);
                    continue;
                }
            }
            var command = new ExecuteAgentToolCommand(tool.ToolName, tool.ActionType, tool.Scope, new(), null, null, null);
            var risk = await ResolveFinanceRiskContextAsync(companyId, command, token);
            var (toolPermissions, toolScopes) = tool.Scope == AgentMailboxEmailTools.Scope
                ? ResolvePolicyBoundaries(profile, authority, tool) : (permissions, scopes);
            var decision = _policyGuardrailEngine.Evaluate(new(companyId, agentId, profile.CompanyId,
                profile.Status, profile.AutonomyLevel, profile.CanReceiveAssignments, toolPermissions, toolScopes,
                profile.ApprovalThresholds, profile.EscalationRules, tool.ToolName, action, tool.Scope, new Dictionary<string, JsonNode?>(),
                null, null, null, IsSensitiveAction(tool.ToolName, false), Guid.Empty, "authority-explanation",
                IsTrustedToolApprovalRequired(tool.ToolName), profile.TriggerLogic, risk));
            var review = decision.ApprovalRequired || tool.State == AgentCapabilityStates.ApprovalRequired;
            checks[tool.ToolName] = new("Tool guardrail", decision.Outcome == PolicyDecisionOutcomeValues.Deny
                ? AgentCapabilityStates.PermissionDenied : review ? AgentCapabilityStates.ApprovalRequired : AgentCapabilityStates.Available,
                decision.ReasonCodes.FirstOrDefault() ?? "policy_checks_passed", decision.Explanation, review);
        }
        return new(authority, checks);
    }
    private readonly VirtualCompanyDbContext _dbContext;
    private readonly ICompanyMembershipContextResolver _companyMembershipContextResolver;
    private readonly IAgentRuntimeProfileResolver _agentRuntimeProfileResolver;
    private readonly IPolicyGuardrailEngine _policyGuardrailEngine;
    private readonly ICompanyToolExecutor _companyToolExecutor;
    private readonly ICompanyToolRegistry _companyToolRegistry;
    private readonly IAuditEventWriter _auditEventWriter;
    private readonly ICorrelationContextAccessor _correlationContextAccessor;
    private readonly IFinanceAgentAuthorizationService _financeAgentAuthorizationService;
    private readonly IAgentEffectiveAuthorityResolver _effectiveAuthorityResolver;
    private readonly ITaskTypePolicyEvaluator _taskPolicies;
    private readonly IDistributedLockProvider _approvalLocks;
    private readonly PersistedCompanyActorScope _persistedActor;
    private readonly ILogger<CompanyAgentToolExecutionService>? _logger;
    private readonly IAgentEmailDraftService? _emailDrafts;

    public CompanyAgentToolExecutionService(
        VirtualCompanyDbContext dbContext,
        ICompanyMembershipContextResolver companyMembershipContextResolver,
        IAgentRuntimeProfileResolver agentRuntimeProfileResolver,
        IPolicyGuardrailEngine policyGuardrailEngine,
        ICompanyToolExecutor companyToolExecutor,
        ICompanyToolRegistry companyToolRegistry,
        IAuditEventWriter auditEventWriter,
        ICorrelationContextAccessor correlationContextAccessor,
        IFinanceAgentAuthorizationService financeAgentAuthorizationService,
        IAgentEffectiveAuthorityResolver effectiveAuthorityResolver,
        ITaskTypePolicyEvaluator taskPolicies,
        IDistributedLockProvider approvalLocks,
        PersistedCompanyActorScope? persistedActor = null,
        ILogger<CompanyAgentToolExecutionService>? logger = null,
        IAgentEmailDraftService? emailDrafts = null)
    {
        _dbContext = dbContext;
        _companyMembershipContextResolver = companyMembershipContextResolver;
        _agentRuntimeProfileResolver = agentRuntimeProfileResolver;
        _policyGuardrailEngine = policyGuardrailEngine;
        _companyToolExecutor = companyToolExecutor;
        _companyToolRegistry = companyToolRegistry;
        _auditEventWriter = auditEventWriter;
        _correlationContextAccessor = correlationContextAccessor;
        _financeAgentAuthorizationService = financeAgentAuthorizationService;
        _effectiveAuthorityResolver = effectiveAuthorityResolver;
        _taskPolicies = taskPolicies;
        _approvalLocks = approvalLocks;
        _persistedActor = persistedActor ?? new();
        _logger = logger;
        _emailDrafts = emailDrafts;
    }

    public async Task<ExecuteAgentToolResultDto> ExecuteAsync(
        Guid companyId,
        Guid agentId,
        ExecuteAgentToolCommand command,
        CancellationToken cancellationToken) =>
        await ExecuteCoreAsync(companyId, agentId, command, null, cancellationToken);

    public async Task<ExecuteAgentToolResultDto> ExecuteDurableAsync(
        Guid companyId,
        Guid agentId,
        Guid persistedActorUserId,
        ExecuteAgentToolCommand command,
        CancellationToken cancellationToken) =>
        await ExecuteCoreAsync(companyId, agentId, command,
            persistedActorUserId == Guid.Empty ? throw new ArgumentException("Persisted actor is required.", nameof(persistedActorUserId)) : persistedActorUserId,
            cancellationToken);

    public async Task<ExecuteAgentToolResultDto> ExecutePersistedTaskAsync(Guid companyId,Guid agentId,ExecuteAgentToolCommand command,CancellationToken ct)
    {
        var task=await _dbContext.WorkTasks.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x=>x.CompanyId==companyId&&x.Id==command.TaskId,ct);
        if(task is null||task.AssignedAgentId!=agentId||task.CreatedByActorType!="user"||!task.CreatedByActorId.HasValue||!TaskTypePolicyCatalogue.All.Any(x=>!x.Finance&&x.Code==task.Type&&x.ToolName==command.ToolName))
            throw new UnauthorizedAccessException("A retained task and authorized originating actor are required.");
        return await ExecuteCoreAsync(companyId,agentId,command,task.CreatedByActorId,ct);
    }
    private async Task<ExecuteAgentToolResultDto> ExecuteCoreAsync(
        Guid companyId,
        Guid agentId,
        ExecuteAgentToolCommand command,
        Guid? durableActorUserId,
        CancellationToken cancellationToken, Guid? sharedChatMessageId = null,
        SharedAgentChatTools.Stage sharedChatStage = SharedAgentChatTools.Stage.Primary)
    {
        ExecuteAgentToolCommandValidator.ValidateAndThrow(command);
        if (command.TaskId.HasValue && await _dbContext.Set<DecisionWorkOrigin>().IgnoreQueryFilters()
                .AnyAsync(x => x.CompanyId == companyId && x.TaskId == command.TaskId.Value, cancellationToken))
            throw new UnauthorizedAccessException("Planning follow-ups are human work. Use a separately authorized action workflow for agent execution.");
        var correlationId = CreateCorrelationId(command.CorrelationId);
        var startedAtUtc = DateTime.UtcNow;
        var executionId = sharedChatMessageId is { } chatMessageId
            ? SharedAgentChatTools.ExecutionId(companyId, chatMessageId, sharedChatStage) : Guid.NewGuid();
        var actionType = ToolActionTypeValues.Parse(command.ActionType);
        var actionTypeValue = actionType.ToStorageValue();
        var toolVersion = ResolveToolVersion(command.ToolName);
        command = command with { SensitiveAction = IsSensitiveAction(command.ToolName, command.SensitiveAction) };

        var attempt = new ToolExecutionAttempt(
            executionId,
            companyId,
            agentId,
            command.ToolName,
            actionType,
            command.Scope,
            command.RequestPayload,
            command.TaskId,
            command.WorkflowInstanceId,
            correlationId,
            startedAtUtc,
            toolVersion: toolVersion);

        _dbContext.ToolExecutionAttempts.Add(attempt);
        if (sharedChatMessageId.HasValue)
        {
            // Reserve the execution before the outbox can reach a provider. The primary key also
            // prevents a duplicate claimant from running a different plan for this chat turn.
            try { await _dbContext.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException)
            {
                _dbContext.Entry(attempt).State = EntityState.Detached;
                if (!await _dbContext.ToolExecutionAttempts.AsNoTracking()
                    .AnyAsync(row => row.CompanyId == companyId && row.Id == executionId, cancellationToken))
                    throw;
                throw new SharedChatToolAlreadyStartedException();
            }
        }

        VirtualCompany.Application.Auth.ResolvedCompanyMembershipContext? membership = null;
        FinanceAgentAuthorizationDecisionDto? actorAuthorization = null;
        Guid actorUserId;
        if (IsFinanceTool(command.ToolName))
        {
            actorAuthorization = await _financeAgentAuthorizationService.AuthorizeAsync(
                new FinanceAgentAuthorizationRequest(
                    companyId,
                    agentId,
                    executionId,
                    command.ToolName,
                    actionType,
                    command.Scope,
                    command.WorkflowInstanceId,
                    correlationId,
                    ActorUserId: durableActorUserId,
                    DelegationAuthorityId: command.DelegationAuthorityId,
                    IsDurableRunContinuation: durableActorUserId.HasValue),
                cancellationToken);

            await WriteActorAuthorizationAuditAsync(actorAuthorization, correlationId, cancellationToken);

            if (!actorAuthorization.IsAllowed)
            {
                var authorizationPolicyDecision = ToPolicyDecision(actorAuthorization, correlationId);
                var callerMessage = "This Finance action is not available for the current actor.";
                var denial = ToolExecutionDenialDto.FromDecision(authorizationPolicyDecision, callerMessage);
                var structuredResult = ToolExecutionResult.Failed(
                    command.ToolName,
                    actionType,
                    ToolExecutionStatus.Denied.ToStorageValue(),
                    "finance_actor_unauthorized",
                    callerMessage,
                    metadata: BuildActorAuthorizationResultMetadata(actorAuthorization, correlationId));
                attempt.MarkDenied(SerializeDecision(authorizationPolicyDecision), structuredResult.ToStructuredPayload(),
                    DateTime.UtcNow, callerMessage);
                await _dbContext.SaveChangesAsync(cancellationToken);

                return new ExecuteAgentToolResultDto(
                    attempt.Id,
                    attempt.Status.ToStorageValue(),
                    null,
                    authorizationPolicyDecision,
                    structuredResult.ToStructuredPayload(),
                    callerMessage,
                    Denial: denial,
                    ActorAuthorization: actorAuthorization);
            }

            actorUserId = actorAuthorization.ActorId!.Value;
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        else if (sharedChatMessageId.HasValue)
        {
            actorUserId = durableActorUserId!.Value;
        }
        else
        {
            membership = durableActorUserId.HasValue ? await RequirePersistedTaskActorAsync(companyId,agentId,command.TaskId,durableActorUserId.Value,cancellationToken) : await RequireMembershipAsync(companyId, cancellationToken);
            actorUserId = membership.UserId;
        }

        var runtimeProfile = await _agentRuntimeProfileResolver.GetCurrentProfileAsync(companyId, agentId, cancellationToken);
        var effectiveAuthority = await _effectiveAuthorityResolver.ResolveAsync(companyId, agentId, cancellationToken);
        var requestedAuthority = effectiveAuthority.Find(command.ToolName, actionType, command.Scope);
        var mailboxAuthority = string.Equals(command.Scope, AgentMailboxEmailTools.Scope, StringComparison.OrdinalIgnoreCase);
        var chatProfileDenies = sharedChatMessageId.HasValue && IsSharedChatToolExplicitlyDenied(
            runtimeProfile.ConfiguredToolPermissions ?? runtimeProfile.ToolPermissions, command.ToolName, actionTypeValue);
        var enforceEffectiveAuthority = sharedChatMessageId.HasValue || mailboxAuthority || IsLauraFinanceAgent(runtimeProfile) ||
                                        string.Equals(command.ToolName, StaticCompanyToolRegistry.SalesPipelineSummary, StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(command.ToolName, StaticCompanyToolRegistry.SalesCatalogRead, StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(command.ToolName, StaticCompanyToolRegistry.MarketingCatalogRead, StringComparison.OrdinalIgnoreCase) ||
                                        IsFinanceTool(command.ToolName) ||
                                        DocumentKnowledgeToolNames.IsRepositoryReadTool(command.ToolName);
        var staleAuthority = (!string.IsNullOrWhiteSpace(command.ExpectedAuthorityVersion) &&
                              !string.Equals(command.ExpectedAuthorityVersion, effectiveAuthority.AuthorityVersion, StringComparison.Ordinal)) ||
                             (!string.IsNullOrWhiteSpace(command.ExpectedAuthorityHash) &&
                              !string.Equals(command.ExpectedAuthorityHash, effectiveAuthority.AuthorityHash, StringComparison.Ordinal));
        if (staleAuthority || chatProfileDenies || (enforceEffectiveAuthority && (requestedAuthority is null || !requestedAuthority.IsUsable)))
        {
            var reasonCode = staleAuthority
                ? AgentAuthorityReasonCodes.Stale
                : chatProfileDenies ? AgentAuthorityReasonCodes.ExplicitlyDenied
                    : requestedAuthority?.ReasonCode ?? AgentAuthorityReasonCodes.ConfigurationRequired;
            var policyReasonCode = staleAuthority ? reasonCode : ToGuardrailCompatibleReasonCode(reasonCode);
            var explanation = staleAuthority
                ? "The effective agent authority changed after this request was prepared. Refresh and review it again."
                : chatProfileDenies ? "The persisted agent profile explicitly denies this chat tool or action."
                    : requestedAuthority?.Explanation ?? "The requested tool is not present in the effective agent authority.";
            var authorityDecision = ToEffectiveAuthorityPolicyDecision(
                companyId, agentId, executionId, command, actionType, correlationId,
                effectiveAuthority, policyReasonCode, explanation);
            var callerMessage = staleAuthority
                ? "Agent permissions changed. Refresh this action before trying again."
                : "This agent capability is not currently available.";
            var denial = ToolExecutionDenialDto.FromDecision(authorityDecision, callerMessage);
            var deniedResult = ToolExecutionResult.Failed(command.ToolName, actionType,
                ToolExecutionStatus.Denied.ToStorageValue(), staleAuthority ? reasonCode : "policy_denied", callerMessage,
                metadata: BuildExecutionResultMetadata(command, authorityDecision, correlationId, executionId,
                    userFacingMessage: callerMessage));
            attempt.MarkDenied(SerializeDecision(authorityDecision), deniedResult.ToStructuredPayload(), DateTime.UtcNow, callerMessage);
            await _dbContext.SaveChangesAsync(cancellationToken);
            return new ExecuteAgentToolResultDto(attempt.Id, attempt.Status.ToStorageValue(), null,
                authorityDecision, deniedResult.ToStructuredPayload(), callerMessage, Denial: denial,
                ActorAuthorization: actorAuthorization, EffectiveAuthorityVersion: effectiveAuthority.AuthorityVersion,
                EffectiveAuthorityHash: effectiveAuthority.AuthorityHash);
        }

        var (toolPermissions, dataScopes) = ResolvePolicyBoundaries(
            runtimeProfile, effectiveAuthority, sharedChatMessageId.HasValue || mailboxAuthority ? requestedAuthority : null);
        var supplierBillPosting = command.ToolName.Equals(SupplierBillAccountingAgentToolIds.PostApproved, StringComparison.OrdinalIgnoreCase);
        var financeRiskContext = supplierBillPosting
            ? await FinanceApprovalContinuationBinding.BuildRiskContextAsync(_dbContext, attempt, cancellationToken)
            : await ResolveFinanceRiskContextAsync(companyId, command, cancellationToken);
        var policyRequest = new PolicyEvaluationRequest(
            companyId,
            agentId,
            runtimeProfile.CompanyId,
            runtimeProfile.Status,
            runtimeProfile.AutonomyLevel,
            runtimeProfile.CanReceiveAssignments,
            toolPermissions,
            dataScopes,
            CloneNodes(runtimeProfile.ApprovalThresholds),
            CloneNodes(runtimeProfile.EscalationRules),
            command.ToolName,
            actionType,
            command.Scope,
            CloneNodes(command.RequestPayload),
            command.ThresholdCategory,
            command.ThresholdKey,
            command.ThresholdValue,
            command.SensitiveAction,
            executionId,
            correlationId,
            IsTrustedToolApprovalRequired(command.ToolName) || sharedChatMessageId.HasValue,
            CloneNodes(runtimeProfile.TriggerLogic),
            financeRiskContext);

        var decision = _policyGuardrailEngine.Evaluate(policyRequest);
        var taskPolicy = await _taskPolicies.CheckAsync(companyId,agentId,command.ToolName,command.TaskId,false,cancellationToken);
        if(taskPolicy is not null && decision.Outcome != PolicyDecisionOutcomeValues.Deny && taskPolicy.State != "available")
            decision = decision with { Outcome = taskPolicy.ReviewRequired ? PolicyDecisionOutcomeValues.RequireApproval : PolicyDecisionOutcomeValues.Deny,
                ReasonCodes = [taskPolicy.ReasonCode], Explanation = taskPolicy.Explanation, ApprovalRequired = taskPolicy.ReviewRequired };
        decision.Metadata["effectiveAuthorityVersion"] = JsonValue.Create(effectiveAuthority.AuthorityVersion);
        decision.Metadata["effectiveAuthorityHash"] = JsonValue.Create(effectiveAuthority.AuthorityHash);
        await WriteBoundaryEnforcementAuditAsync(
            companyId,
            agentId,
            command,
            decision,
            runtimeProfile,
            attempt.Id,
            correlationId,
            cancellationToken);

        var serializedDecision = SerializeDecision(decision);
        if (string.Equals(decision.Outcome, PolicyDecisionOutcomeValues.Deny, StringComparison.OrdinalIgnoreCase))
        {
            if (IsFinanceTool(command.ToolName))
            {
                FinanceAgentAuthorityTelemetry.RecordApproval(command.ToolName, "denied",
                    decision.ReasonCodes.FirstOrDefault() ?? "policy_denied");
            }

            var callerMessage = BuildCallerMessage(decision);
            var denial = ToolExecutionDenialDto.FromDecision(decision, callerMessage);
            var structuredResult = ToolExecutionResult.Failed(
                command.ToolName,
                actionType,
                ToolExecutionStatus.Denied.ToStorageValue(),
                "policy_denied",
                callerMessage,
                metadata: BuildExecutionResultMetadata(command, decision, correlationId, executionId, userFacingMessage: callerMessage));
            attempt.MarkDenied(serializedDecision, structuredResult.ToStructuredPayload(), DateTime.UtcNow, callerMessage);

            await _auditEventWriter.WriteAsync(
                new AuditEventWriteRequest(
                    companyId,
                    AuditActorTypes.Agent,
                    agentId,
                    AuditEventActions.AgentToolExecutionDenied,
                    AuditTargetTypes.AgentToolExecution,
                    attempt.Id.ToString("N"),
                    AuditEventOutcomes.Denied,
                    DataSources: ["agent_execution", "policy_guardrail", "http_request"],
                    CorrelationId: correlationId,
                    RationaleSummary: BuildAuditRationaleSummary(decision),
                    Metadata: BuildAuditMetadata(command, decision)),
                cancellationToken);

            await _dbContext.SaveChangesAsync(cancellationToken);

            return new ExecuteAgentToolResultDto(
                attempt.Id,
                attempt.Status.ToStorageValue(),
                null,
                decision,
                structuredResult.ToStructuredPayload(),
                callerMessage,
                Denial: denial,
                ActorAuthorization: actorAuthorization,
                EffectiveAuthorityVersion: effectiveAuthority.AuthorityVersion,
                EffectiveAuthorityHash: effectiveAuthority.AuthorityHash);
        }

        if (supplierBillPosting && financeRiskContext?.BackendVerified != true)
            return await BlockSupplierBillPostingAsync(attempt, decision, cancellationToken);

        if (string.Equals(decision.Outcome, PolicyDecisionOutcomeValues.RequireApproval, StringComparison.OrdinalIgnoreCase))
        {
            AgentEmailDraftView? mailboxDraft = null;
            if (AgentMailboxApprovalMaterial.IsSend(command.ToolName))
            {
                try
                {
                    if (_emailDrafts is null)
                        throw new AgentEmailDraftException("mailbox_service_unavailable");
                    mailboxDraft = await AgentMailboxApprovalMaterial.RequireReadyForApprovalAsync(_emailDrafts,
                        companyId, actorUserId, attempt.RequestPayload, cancellationToken);
                }
                catch (Exception ex) when (ex is AgentEmailDraftException or UnauthorizedAccessException)
                {
                    var code = ex is AgentEmailDraftException draftError ? draftError.ReasonCode : "mailbox_access_denied";
                    var summary = MailboxToolMessages.Explain(code);
                    var failed = ToolExecutionResult.Failed(command.ToolName, actionType,
                        ToolExecutionStatus.Failed.ToStorageValue(), code, summary,
                        new() { ["userSafeSummary"] = JsonValue.Create(summary) });
                    attempt.MarkFailed(serializedDecision, failed.ToStructuredPayload());
                    await _dbContext.SaveChangesAsync(cancellationToken);
                    return new ExecuteAgentToolResultDto(attempt.Id, attempt.Status.ToStorageValue(), null,
                        decision, failed.ToStructuredPayload(), summary,
                        EffectiveAuthorityVersion: effectiveAuthority.AuthorityVersion,
                        EffectiveAuthorityHash: effectiveAuthority.AuthorityHash);
                }
            }

            FinanceAgentAuthorityTelemetry.RecordApproval(command.ToolName, "approval_required",
                decision.ReasonCodes.FirstOrDefault() ?? "approval_required");
            var thresholdContext = BuildThresholdContext(command, decision, effectiveAuthority);
            if (sharedChatMessageId is { } proposedMessageId)
                thresholdContext[SharedChatMessageKey] = JsonValue.Create(proposedMessageId.ToString("D"));
            var approvalRequestId = Guid.NewGuid();
            await using var postingApprovalLock = await AcquireSupplierBillPostingApprovalLockAsync(attempt, cancellationToken);
            if (_companyToolRegistry.TryGetTool(command.ToolName, out var approvalTool) &&
                approvalTool.FinanceRiskClassification is not null)
            {
                var approvalBinding = await FinanceApprovalContinuationBinding.CreateAsync(
                    _dbContext,
                    _companyToolRegistry,
                    attempt,
                    approvalRequestId,
                    actorUserId,
                    command.DelegationAuthorityId,
                    decision,
                    effectiveAuthority,
                    decision.Audit?.EvaluatedAtUtc ?? DateTime.UtcNow,
                    cancellationToken,
                    command.FinanceAutonomyContext);
                if (supplierBillPosting && !FinanceApprovalContinuationBinding.HasApprovedSupplierBillPostingTarget(approvalBinding))
                    return await BlockSupplierBillPostingAsync(attempt, decision, cancellationToken);

                if (postingApprovalLock is not null &&
                    await FindSupplierBillPostingApprovalAsync(attempt, actorUserId, approvalBinding, cancellationToken) is { } existing)
                {
                    attempt.MarkAwaitingApproval(existing.Approval.Id, serializedDecision,
                        new Dictionary<string, JsonNode?> { [ReusedPostingExecutionKey] = JsonValue.Create(existing.Attempt.Id) });
                    await _dbContext.SaveChangesAsync(cancellationToken);
                    return new ExecuteAgentToolResultDto(
                        existing.Attempt.Id, existing.Attempt.Status.ToStorageValue(), existing.Approval.Id,
                        decision, existing.Attempt.ResultPayload, BuildCallerMessage(decision),
                        CloneNodes(existing.Approval.DecisionChain), ActorAuthorization: actorAuthorization,
                        EffectiveAuthorityVersion: effectiveAuthority.AuthorityVersion,
                        EffectiveAuthorityHash: effectiveAuthority.AuthorityHash);
                }
                thresholdContext["approvalBinding"] = approvalBinding;
                thresholdContext["normalizedPayloadHash"] = approvalBinding["normalizedPayloadHash"]?.DeepClone();
                thresholdContext["targetSnapshotHash"] = approvalBinding["targetSnapshotHash"]?.DeepClone();
                thresholdContext["businessIdempotencyKey"] = approvalBinding["businessIdempotencyKey"]?.DeepClone();
                thresholdContext["expiresUtc"] = approvalBinding["expiresUtc"]?.DeepClone();
            }

            var approvalRequest = new ApprovalRequest(
                approvalRequestId,
                companyId,
                agentId,
                attempt.Id,
                actorUserId,
                command.ToolName,
                actionType,
                TryGetNonEmptyString(decision.Metadata, "approvalTarget"),
                thresholdContext,
                serializedDecision,
                null);
            var decisionChain = BuildApprovalDecisionChain(command, decision, approvalRequest.Id, attempt.Id, actorUserId,
                effectiveAuthority);
            if (mailboxDraft is not null)
                decisionChain["reviewMaterialHash"] = JsonValue.Create(ApprovalReviewMaterialHasher.ComputeHash(approvalRequest,
                    AgentMailboxApprovalMaterial.ReviewMaterial(attempt, mailboxDraft)));
            approvalRequest.SetDecisionChain(decisionChain);
            var structuredResult = ToolExecutionResult.Failed(
                command.ToolName,
                actionType,
                ToolExecutionStatus.AwaitingApproval.ToStorageValue(),
                "approval_required",
                BuildCallerMessage(decision),
                CloneNodes(decisionChain),
                BuildExecutionResultMetadata(command, decision, correlationId, executionId, approvalRequest.Id));

            _dbContext.ApprovalRequests.Add(approvalRequest);
            attempt.MarkAwaitingApproval(approvalRequest.Id, serializedDecision, structuredResult.ToStructuredPayload(), DateTime.UtcNow);

            await _auditEventWriter.WriteAsync(
                new AuditEventWriteRequest(
                    companyId,
                    AuditActorTypes.User,
                    actorUserId,
                    AuditEventActions.AgentToolExecutionApprovalRequested,
                    AuditTargetTypes.ApprovalRequest,
                    approvalRequest.Id.ToString("N"),
                    AuditEventOutcomes.Pending,
                    DataSources: ["agent_execution", "policy_guardrail", "http_request"],
                    CorrelationId: correlationId,
                    RationaleSummary: decision.Explanation,
                    Metadata: BuildAuditMetadata(command, decision, approvalRequest.Id)),
                cancellationToken);

            await _dbContext.SaveChangesAsync(cancellationToken);

            return new ExecuteAgentToolResultDto(
                attempt.Id,
                attempt.Status.ToStorageValue(),
                approvalRequest.Id,
                decision,
                structuredResult.ToStructuredPayload(),
                structuredResult.Summary,
                CloneNodes(decisionChain),
                ActorAuthorization: actorAuthorization,
                EffectiveAuthorityVersion: effectiveAuthority.AuthorityVersion,
                EffectiveAuthorityHash: effectiveAuthority.AuthorityHash);
        }

        try
        {
            if (IsFinanceTool(command.ToolName))
            {
                FinanceAgentAuthorityTelemetry.RecordApproval(command.ToolName, "allowed", "policy_allowed");
            }

            var result = await _companyToolExecutor.ExecuteAsync(
            new ToolExecutionRequest(
                companyId,
                agentId,
                command.ToolName,
                actionType,
                command.Scope,
                CloneNodes(command.RequestPayload),
                command.TaskId,
                command.WorkflowInstanceId,
                correlationId,
                executionId,
                toolVersion,
                actorUserId),
            cancellationToken);
            result = NormalizeStructuredResult(result, command);

            if (string.Equals(result.Status, ToolExecutionStatus.Denied.ToStorageValue(), StringComparison.OrdinalIgnoreCase))
            {
                attempt.MarkDenied(serializedDecision, result.ToStructuredPayload(), DateTime.UtcNow, result.ErrorMessage ?? result.ErrorCode);

                await _auditEventWriter.WriteAsync(
                new AuditEventWriteRequest(
                    companyId,
                    AuditActorTypes.Agent,
                    agentId,
                    AuditEventActions.AgentToolExecutionDenied,
                    AuditTargetTypes.AgentToolExecution,
                    attempt.Id.ToString("N"),
                    AuditEventOutcomes.Denied,
                    DataSources: ["agent_execution", "policy_guardrail", "tool_registry"],
                    CorrelationId: correlationId,
                    RationaleSummary: result.Summary,
                    Metadata: BuildAuditMetadata(command, decision)),
                cancellationToken);

                await _dbContext.SaveChangesAsync(cancellationToken);

                return new ExecuteAgentToolResultDto(
                attempt.Id,
                attempt.Status.ToStorageValue(),
                null,
                decision,
                result.ToStructuredPayload(),
                    result.Summary,
                    ActorAuthorization: actorAuthorization,
                    EffectiveAuthorityVersion: effectiveAuthority.AuthorityVersion,
                    EffectiveAuthorityHash: effectiveAuthority.AuthorityHash);
            }

            if (!result.Success)
            {
                attempt.MarkFailed(serializedDecision, result.ToStructuredPayload(), DateTime.UtcNow);
                await _auditEventWriter.WriteAsync(
                    new AuditEventWriteRequest(
                        companyId,
                        AuditActorTypes.Agent,
                        agentId,
                        AuditEventActions.AgentToolExecutionExecuted,
                        AuditTargetTypes.AgentToolExecution,
                        attempt.Id.ToString("N"),
                        AuditEventOutcomes.Failed,
                        DataSources: ["agent_execution", "policy_guardrail", "finance_application"],
                        CorrelationId: correlationId,
                        RationaleSummary: result.Summary,
                        Metadata: BuildAuditMetadata(command, decision, result: result)),
                    cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);
                return new ExecuteAgentToolResultDto(
                    attempt.Id, attempt.Status.ToStorageValue(), null, decision,
                    result.ToStructuredPayload(), result.Summary,
                    ActorAuthorization: actorAuthorization,
                    EffectiveAuthorityVersion: effectiveAuthority.AuthorityVersion,
                    EffectiveAuthorityHash: effectiveAuthority.AuthorityHash);
            }

            attempt.MarkExecuted(serializedDecision, result.ToStructuredPayload(), DateTime.UtcNow);

            await _auditEventWriter.WriteAsync(
            new AuditEventWriteRequest(
                companyId,
                AuditActorTypes.User,
                actorUserId,
                AuditEventActions.AgentToolExecutionExecuted,
                AuditTargetTypes.AgentToolExecution,
                attempt.Id.ToString("N"),
                AuditEventOutcomes.Succeeded,
                DataSources: ["agent_execution", "policy_guardrail", "http_request"],
                CorrelationId: correlationId,
                RationaleSummary: result.Summary,
                Metadata: BuildAuditMetadata(command, decision, result: result)),
            cancellationToken);

            await _dbContext.SaveChangesAsync(cancellationToken);

            return new ExecuteAgentToolResultDto(
            attempt.Id,
            attempt.Status.ToStorageValue(),
            null,
            decision,
            result.ToStructuredPayload(),
            result.Summary,
            ActorAuthorization: actorAuthorization,
            EffectiveAuthorityVersion: effectiveAuthority.AuthorityVersion,
            EffectiveAuthorityHash: effectiveAuthority.AuthorityHash);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Registered tool {ToolName} execution {ExecutionId} failed.", command.ToolName, executionId);
            var failedResult = ToolExecutionResult.Failed(
                command.ToolName,
                actionType,
                ToolExecutionStatus.Failed.ToStorageValue(),
                "tool_execution_failed",
                "The tool execution failed before a structured successful response was produced.",
                metadata: BuildExecutionResultMetadata(command, decision, correlationId, executionId, exceptionType: ex.GetType().Name));
            attempt.MarkFailed(serializedDecision, failedResult.ToStructuredPayload(), DateTime.UtcNow);

            await _auditEventWriter.WriteAsync(
                new AuditEventWriteRequest(
                    companyId,
                    AuditActorTypes.User,
                    actorUserId,
                    AuditEventActions.AgentToolExecutionExecuted,
                    AuditTargetTypes.AgentToolExecution,
                    attempt.Id.ToString("N"),
                    AuditEventOutcomes.Failed,
                    DataSources: ["agent_execution", "policy_guardrail", "http_request"],
                    CorrelationId: correlationId,
                    RationaleSummary: failedResult.Summary,
                    Metadata: BuildAuditMetadata(command, decision)),
                cancellationToken);

            await _dbContext.SaveChangesAsync(cancellationToken);

            return new ExecuteAgentToolResultDto(
                attempt.Id,
                attempt.Status.ToStorageValue(),
                null,
                decision,
                failedResult.ToStructuredPayload(),
                failedResult.Summary,
                ActorAuthorization: actorAuthorization,
                EffectiveAuthorityVersion: effectiveAuthority.AuthorityVersion,
                EffectiveAuthorityHash: effectiveAuthority.AuthorityHash);
        }
    }

    private bool IsFinanceTool(string toolName) =>
        _companyToolRegistry.TryGetTool(toolName, out var registration) &&
        registration.Scopes.Contains("finance");

    private Task WriteActorAuthorizationAuditAsync(
        FinanceAgentAuthorizationDecisionDto decision,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["actorType"] = decision.ActorType,
            ["membershipState"] = decision.MembershipState,
            ["toolName"] = decision.ToolName,
            ["actionType"] = decision.ActionType,
            ["scope"] = decision.Scope,
            ["requiredCompanyPolicies"] = string.Join(",", decision.RequiredCompanyPolicies),
            ["requiredFinancePermissions"] = string.Join(",", decision.RequiredFinancePermissions),
            ["authorizationOutcome"] = decision.Outcome,
            ["authorizationReasonCode"] = decision.ReasonCode,
            ["authorizationPolicyVersion"] = decision.PolicyVersion,
            ["authorizationEvidence"] = string.Join(",", decision.Evidence.Select(static item =>
                $"{item.Type}:{item.Reference}:{item.Result}")),
            ["executionId"] = decision.ExecutionId.ToString("N"),
            ["delegationAuthorityId"] = decision.DelegationAuthorityId?.ToString("N"),
            ["originatingWorkflowInstanceId"] = decision.OriginatingWorkflowInstanceId?.ToString("N")
        };

        return _auditEventWriter.WriteAsync(
            new AuditEventWriteRequest(
                decision.CompanyId,
                string.Equals(decision.ActorType, FinanceAgentActorTypes.Human, StringComparison.Ordinal)
                    ? AuditActorTypes.User
                    : AuditActorTypes.System,
                decision.ActorId,
                AuditEventActions.FinanceAgentToolAuthorizationEvaluated,
                AuditTargetTypes.AgentToolExecution,
                decision.ExecutionId.ToString("N"),
                decision.IsAllowed ? AuditEventOutcomes.Succeeded : AuditEventOutcomes.Denied,
                DataSources: ["agent_execution", "finance_actor_authorization", "company_membership"],
                CorrelationId: correlationId,
                RationaleSummary: decision.Explanation,
                Metadata: metadata),
            cancellationToken);
    }

    private static ToolExecutionDecisionDto ToPolicyDecision(
        FinanceAgentAuthorizationDecisionDto authorization,
        string correlationId)
    {
        var metadata = BuildActorAuthorizationResultMetadata(authorization, correlationId);
        metadata["executionState"] = JsonValue.Create("blocked_before_guardrail");
        return new ToolExecutionDecisionDto(
            PolicyDecisionOutcomeValues.Deny,
            [authorization.ReasonCode],
            authorization.Explanation,
            "actor_authorization",
            authorization.ActionType,
            authorization.Scope,
            false,
            metadata,
            Reasons: [new PolicyDecisionReasonDto(authorization.ReasonCode, "actor_authorization", authorization.Explanation)],
            Tenant: new PolicyDecisionTenantContextDto(authorization.CompanyId, authorization.CompanyId, true),
            Actor: new PolicyDecisionActorContextDto(authorization.AgentId, "authorization_denied", false),
            Tool: new PolicyDecisionToolContextDto(authorization.ToolName, authorization.ActionType, authorization.Scope),
            Audit: new PolicyDecisionAuditContextDto(authorization.ExecutionId, correlationId,
                authorization.EvaluatedAtUtc, "default_deny", authorization.PolicyVersion));
    }

    private static ToolExecutionDecisionDto ToEffectiveAuthorityPolicyDecision(
        Guid companyId,
        Guid agentId,
        Guid executionId,
        ExecuteAgentToolCommand command,
        ToolActionType actionType,
        string correlationId,
        AgentEffectiveAuthorityDto authority,
        string reasonCode,
        string explanation)
    {
        var metadata = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
        {
            ["executionState"] = JsonValue.Create("blocked_before_guardrail"),
            ["effectiveAuthorityVersion"] = JsonValue.Create(authority.AuthorityVersion),
            ["effectiveAuthorityHash"] = JsonValue.Create(authority.AuthorityHash),
            ["expectedAuthorityVersion"] = string.IsNullOrWhiteSpace(command.ExpectedAuthorityVersion) ? null : JsonValue.Create(command.ExpectedAuthorityVersion),
            ["expectedAuthorityHash"] = string.IsNullOrWhiteSpace(command.ExpectedAuthorityHash) ? null : JsonValue.Create(command.ExpectedAuthorityHash)
        };
        return new ToolExecutionDecisionDto(
            PolicyDecisionOutcomeValues.Deny,
            [reasonCode],
            explanation,
            authority.AutonomyLevel,
            actionType.ToStorageValue(),
            command.Scope,
            false,
            metadata,
            Reasons: [new PolicyDecisionReasonDto(reasonCode, "effective_authority", explanation)],
            Tenant: new PolicyDecisionTenantContextDto(companyId, companyId, true),
            Actor: new PolicyDecisionActorContextDto(agentId, authority.AgentStatus,
                authority.AgentStatus.Equals("active", StringComparison.OrdinalIgnoreCase)),
            Tool: new PolicyDecisionToolContextDto(command.ToolName, actionType.ToStorageValue(), command.Scope),
            Audit: new PolicyDecisionAuditContextDto(executionId, correlationId, DateTime.UtcNow,
                "default_deny", authority.AuthorityVersion));
    }

    private static string ToGuardrailCompatibleReasonCode(string authorityReasonCode) => authorityReasonCode switch
    {
        AgentAuthorityReasonCodes.ExplicitlyDenied => PolicyDecisionReasonCodes.ToolExplicitlyDenied,
        AgentAuthorityReasonCodes.ActionDenied => PolicyDecisionReasonCodes.ToolActionNotPermitted,
        AgentAuthorityReasonCodes.ScopeDenied => PolicyDecisionReasonCodes.ScopeNotPermitted,
        AgentAuthorityReasonCodes.AgentInactive => PolicyDecisionReasonCodes.AgentStatusDisallowsExecution,
        _ => PolicyDecisionReasonCodes.ToolNotPermitted
    };

    private static Dictionary<string, JsonNode?> BuildActorAuthorizationResultMetadata(
        FinanceAgentAuthorizationDecisionDto decision,
        string correlationId) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["actorType"] = JsonValue.Create(decision.ActorType),
            ["membershipState"] = JsonValue.Create(decision.MembershipState),
            ["authorizationOutcome"] = JsonValue.Create(decision.Outcome),
            ["authorizationReasonCode"] = JsonValue.Create(decision.ReasonCode),
            ["authorizationPolicyVersion"] = JsonValue.Create(decision.PolicyVersion),
            ["requiredCompanyPolicies"] = JsonSerializer.SerializeToNode(decision.RequiredCompanyPolicies),
            ["requiredFinancePermissions"] = JsonSerializer.SerializeToNode(decision.RequiredFinancePermissions),
            ["correlationId"] = JsonValue.Create(correlationId),
            ["executionId"] = JsonValue.Create(decision.ExecutionId)
        };

    internal async Task<VirtualCompany.Application.Auth.ResolvedCompanyMembershipContext> RequirePersistedTaskActorAsync(Guid company,Guid agent,Guid? taskId,Guid actor,CancellationToken ct)
    {
        var task=await _dbContext.WorkTasks.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x=>x.CompanyId==company&&x.Id==taskId&&x.AssignedAgentId==agent&&x.CreatedByActorType=="user"&&x.CreatedByActorId==actor,ct)
            ??throw new UnauthorizedAccessException("The retained task actor or assignment changed.");
        var entry=TaskTypePolicyCatalogue.All.SingleOrDefault(x=>!x.Finance&&x.Code==task.Type)??throw new UnauthorizedAccessException();
        var member=await _dbContext.CompanyMemberships.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x=>x.CompanyId==company&&x.UserId==actor&&x.Status==CompanyMembershipStatus.Active,ct)??throw new UnauthorizedAccessException("The originating company membership is no longer active.");
        if(member.Role is not (CompanyMembershipRole.Owner or CompanyMembershipRole.Admin)) {
            var area=entry.Department switch{"Sales"=>ResponsibilityArea.Sales,"Marketing"=>ResponsibilityArea.Marketing,_=>ResponsibilityArea.CustomerSupport};
            if(member.Role!=CompanyMembershipRole.Manager||!await _dbContext.CompanyResponsibilityAssignments.IgnoreQueryFilters().AnyAsync(x=>x.CompanyId==company&&x.AssignedMembershipId==member.Id&&x.ResponsibilityArea==area,ct))throw new UnauthorizedAccessException("The originating actor no longer manages this task responsibility.");
        }
        var companyName=await _dbContext.Companies.IgnoreQueryFilters().Where(x=>x.Id==company).Select(x=>x.Name).SingleAsync(ct);
        return new(member.Id,company,actor,companyName,member.Role,member.Status);
    }
    private async Task<VirtualCompany.Application.Auth.ResolvedCompanyMembershipContext> RequireMembershipAsync(
        Guid companyId,
        CancellationToken cancellationToken)
    {
        var membership = await _companyMembershipContextResolver.ResolveAsync(companyId, cancellationToken);
        if (membership is null)
        {
            throw new UnauthorizedAccessException("The current user does not have an active membership in the requested company.");
        }

        return membership;
    }

    private (Dictionary<string, JsonNode?> ToolPermissions, Dictionary<string, JsonNode?> DataScopes) ResolvePolicyBoundaries(
        AgentRuntimeProfileDto runtimeProfile,
        AgentEffectiveAuthorityDto effectiveAuthority,
        EffectiveAgentToolAuthorityDto? verifiedChatAuthority = null)
    {
        var toolPermissions = CloneNodes(runtimeProfile.ToolPermissions);
        var dataScopes = CloneNodes(runtimeProfile.DataScopes);
        if (verifiedChatAuthority is { IsUsable: true } grant)
        {
            // The chat request passed the exact tool/action/scope authority and version checks before this projection.
            // Keep the profile's denial rules and avoid applying legacy role-wide scopes to the approved combination.
            toolPermissions["allowed"] = ToJsonArray([grant.ToolName]);
            toolPermissions["actions"] = ToJsonArray([grant.ActionType]);
            dataScopes[grant.ActionType] = ToJsonArray([grant.Scope]);
            return (toolPermissions, dataScopes);
        }

        var repositoryAuthorities = effectiveAuthority.Tools
            .Where(authority =>
                authority.IsUsable &&
                string.Equals(authority.GrantSource, AgentAuthorityGrantSources.DocumentRepositoryGrant, StringComparison.Ordinal) &&
                DocumentKnowledgeToolNames.IsRepositoryGrantTool(authority.ToolName))
            .ToArray();

        if (IsAlexSalesAgent(runtimeProfile))
        {
            var definitions = _companyToolRegistry.ListToolDefinitions().Where(x => x.ToolName.StartsWith("sales.", StringComparison.OrdinalIgnoreCase)).ToArray();
            var alexAllowedTools = definitions.Select(x => x.ToolName)
                .Concat(repositoryAuthorities.Select(authority => authority.ToolName))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var alexAllowedActions = definitions.Select(x => x.ActionType.ToStorageValue())
                .Concat(repositoryAuthorities.Select(authority => authority.ActionType))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return (
                new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["allowed"] = ToJsonArray(alexAllowedTools),
                    ["actions"] = ToJsonArray(alexAllowedActions),
                    ["denied"] = ToJsonArray(_companyToolRegistry.ListTools().Select(x => x.ToolName).Except(alexAllowedTools, StringComparer.OrdinalIgnoreCase).ToArray()),
                    ["deniedActions"] = new JsonArray()
                },
                new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["read"] = repositoryAuthorities.Length == 0
                        ? new JsonArray("sales", "prospecting")
                        : new JsonArray("sales", "prospecting", "knowledge"),
                    ["recommend"] = new JsonArray("sales", "prospecting"),
                    ["execute"] = new JsonArray("sales", "prospecting"),
                    ["write"] = new JsonArray()
                });
        }

        if (!IsLauraFinanceAgent(runtimeProfile))
        {
            if (repositoryAuthorities.Length > 0)
            {
                MergePermissionValues(toolPermissions, "allowed", repositoryAuthorities.Select(authority => authority.ToolName));
                MergePermissionValues(toolPermissions, "actions", [ToolActionType.Read.ToStorageValue()]);
                RemovePermissionValues(toolPermissions, "denied", repositoryAuthorities.Select(authority => authority.ToolName));
                MergePermissionValues(dataScopes, ToolActionType.Read.ToStorageValue(), ["knowledge"]);
            }
            return (toolPermissions, dataScopes);
        }

        var granted = effectiveAuthority.Tools.Where(authority => authority.IsUsable).ToArray();
        var allowedTools = granted
            .Select(authority => authority.ToolName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var allowedActions = granted
            .Select(authority => authority.ActionType)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(action => action, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var deniedTools = _companyToolRegistry
            .ListTools()
            .Select(tool => tool.ToolName)
            .Except(allowedTools, StringComparer.OrdinalIgnoreCase)
            .OrderBy(tool => tool, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return (
            new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
            {
                ["allowed"] = ToJsonArray(allowedTools),
                ["actions"] = ToJsonArray(allowedActions),
                ["denied"] = ToJsonArray(deniedTools),
                ["deniedActions"] = new JsonArray()
            },
            new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
            {
                ["read"] = repositoryAuthorities.Length == 0
                    ? new JsonArray(JsonValue.Create("finance"))
                    : new JsonArray(JsonValue.Create("finance"), JsonValue.Create("knowledge")),
                ["recommend"] = new JsonArray(JsonValue.Create("finance")),
                ["execute"] = new JsonArray(JsonValue.Create("finance")),
                ["write"] = new JsonArray()
            });
    }

    private static bool IsLauraFinanceAgent(AgentRuntimeProfileDto runtimeProfile) =>
        string.Equals(runtimeProfile.TemplateId, LauraFinanceAgentSeedData.TemplateId, StringComparison.OrdinalIgnoreCase) ||
        (string.Equals(runtimeProfile.DisplayName, "Laura", StringComparison.OrdinalIgnoreCase) &&
         string.Equals(runtimeProfile.Department, "Finance", StringComparison.OrdinalIgnoreCase));

    private static bool IsAlexSalesAgent(AgentRuntimeProfileDto runtimeProfile) =>
        string.Equals(runtimeProfile.TemplateId, "sales", StringComparison.OrdinalIgnoreCase) ||
        (string.Equals(runtimeProfile.DisplayName, "Alex", StringComparison.OrdinalIgnoreCase) &&
         string.Equals(runtimeProfile.Department, "Sales", StringComparison.OrdinalIgnoreCase));

    private static void MergePermissionValues(
        IDictionary<string, JsonNode?> target,
        string key,
        IEnumerable<string> values)
    {
        var merged = ReadJsonStrings(target.TryGetValue(key, out var existing) ? existing : null)
            .Concat(values)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        target[key] = ToJsonArray(merged);
    }

    internal static bool IsSharedChatToolExplicitlyDenied(
        IReadOnlyDictionary<string, JsonNode?> permissions, string toolName, string action) =>
        ReadJsonStrings(permissions.GetValueOrDefault("denied"))
            .Any(value => string.Equals(value.Trim(), toolName, StringComparison.OrdinalIgnoreCase)) ||
        ReadJsonStrings(permissions.GetValueOrDefault("deniedActions"))
            .Any(value => string.Equals(value.Trim(), action, StringComparison.OrdinalIgnoreCase));

    internal async Task<bool> IsSharedChatToolExplicitlyDeniedAsync(
        Guid companyId, Guid agentId, string toolName, string action, CancellationToken ct)
    {
        var permissions = await _dbContext.Agents.AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.Id == agentId)
            .Select(item => item.Tools).SingleOrDefaultAsync(ct);
        return permissions is null || IsSharedChatToolExplicitlyDenied(permissions, toolName, action);
    }

    private static void RemovePermissionValues(
        IDictionary<string, JsonNode?> target,
        string key,
        IEnumerable<string> values)
    {
        var removed = values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        target[key] = ToJsonArray(ReadJsonStrings(target.TryGetValue(key, out var existing) ? existing : null)
            .Where(value => !removed.Contains(value))
            .ToArray());
    }

    private static IReadOnlyList<string> ReadJsonStrings(JsonNode? node) =>
        node is JsonArray array
            ? array.OfType<JsonValue>()
                .Select(value => value.TryGetValue<string>(out var text) ? text : null)
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .Select(text => text!)
                .ToArray()
            : [];

    private Task WriteBoundaryEnforcementAuditAsync(
        Guid companyId,
        Guid agentId,
        ExecuteAgentToolCommand command,
        ToolExecutionDecisionDto decision,
        AgentRuntimeProfileDto runtimeProfile,
        Guid executionId,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var boundaryDecisionOutcome = ResolveBoundaryDecisionOutcome(decision);

        return _auditEventWriter.WriteAsync(
            new AuditEventWriteRequest(
                companyId,
                AuditActorTypes.Agent,
                agentId,
                AuditEventActions.BoundaryEnforcement,
                AuditTargetTypes.AgentToolExecution,
                executionId.ToString("N"),
                ResolveBoundaryAuditOutcome(decision),
                DataSources: ["agent_execution", "policy_guardrail"],
                CorrelationId: correlationId,
                RationaleSummary: BuildAuditRationaleSummary(decision),
                Metadata: BuildAuditMetadata(command, decision),
                AgentName: runtimeProfile.DisplayName,
                AgentRole: runtimeProfile.RoleName,
                ResponsibilityDomain: runtimeProfile.Department,
                PromptProfileVersion: BuildPromptProfileVersion(runtimeProfile),
                BoundaryDecisionOutcome: boundaryDecisionOutcome,
                BoundaryReasonCode: string.Equals(boundaryDecisionOutcome, AuditBoundaryDecisionOutcomes.DeniedByPolicy, StringComparison.OrdinalIgnoreCase)
                    ? AuditReasonCodes.BoundaryDeniedByPolicy
                    : null),
            cancellationToken);
    }

    private static string BuildPromptProfileVersion(AgentRuntimeProfileDto agent) =>
        agent.UpdatedUtc.ToUniversalTime().ToString("yyyyMMddHHmmss");

    private static Dictionary<string, string?> BuildAuditMetadata(
        ExecuteAgentToolCommand command,
        ToolExecutionDecisionDto decision,
        Guid? approvalRequestId = null,
        ToolExecutionResult? result = null)
    {
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["toolName"] = command.ToolName,
            ["actionType"] = ToolActionTypeValues.Parse(command.ActionType).ToStorageValue(),
            ["scope"] = command.Scope,
            ["policyOutcome"] = decision.Outcome,
            ["approvalRequired"] = decision.ApprovalRequired ? "true" : "false",
            ["autonomyLevel"] = decision.EvaluatedAutonomyLevel,
            ["reasonCodes"] = string.Join(",", decision.ReasonCodes),
            ["policyDecisionSchemaVersion"] = decision.SchemaVersion,
            ["policyEvaluationVersion"] = decision.Audit?.PolicyVersion,
            ["policyCorrelationId"] = decision.Audit?.CorrelationId,
            ["executionId"] = decision.Audit is null ? null : decision.Audit.ExecutionId.ToString("N"),
            ["approvalRequirementType"] = decision.ApprovalRequirement?.RequirementType,
            ["executionState"] = TryGetNonEmptyString(decision.Metadata, "executionState"),
            ["primaryReasonCode"] = GetPrimaryReasonCode(decision),
            ["riskPolicyVersion"] = TryGetNonEmptyString(decision.Metadata, "riskPolicyVersion"),
            ["financeApprovalPolicyVersion"] = TryGetNonEmptyString(decision.Metadata, "financeApprovalPolicyVersion")
        };

        if (approvalRequestId.HasValue)
        {
            metadata["approvalRequestId"] = approvalRequestId.Value.ToString("N");
        }

        if (decision.ThresholdEvaluations is not null)
        {
            metadata["thresholdEvaluationCount"] = decision.ThresholdEvaluations.Count.ToString(CultureInfo.InvariantCulture);
        }

        if (result?.Metadata is not null)
        {
            foreach (var key in new[]
                     {
                         "sourceDocumentHandles",
                         "sourceDocumentIds",
                         "sourceRepositoryHandles",
                         "sourceCount",
                         "retrievalStatus",
                         "evidenceClassification"
                     })
            {
                if (result.Metadata.TryGetValue(key, out var value))
                    metadata[key] = ToAuditMetadataValue(value);
            }
        }

        return metadata;
    }

    private static string? ToAuditMetadataValue(JsonNode? value)
    {
        if (value is JsonArray array)
        {
            return string.Join(",", array.Take(50).Select(item => item is JsonValue jsonValue &&
                jsonValue.TryGetValue<string>(out var text) ? text : item?.ToJsonString()));
        }
        if (value is JsonValue scalar)
        {
            if (scalar.TryGetValue<string>(out var text)) return text;
            if (scalar.TryGetValue<int>(out var integer)) return integer.ToString(CultureInfo.InvariantCulture);
            if (scalar.TryGetValue<bool>(out var boolean)) return boolean ? "true" : "false";
        }
        return null;
    }

    private static Dictionary<string, JsonNode?> BuildThresholdContext(
        ExecuteAgentToolCommand command,
        ToolExecutionDecisionDto decision,
        AgentEffectiveAuthorityDto effectiveAuthority)
    {
        var thresholdContext = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(command.ThresholdCategory))
        {
            thresholdContext["thresholdCategory"] = JsonValue.Create(command.ThresholdCategory.Trim());
        }

        if (!string.IsNullOrWhiteSpace(command.ThresholdKey))
        {
            thresholdContext["thresholdKey"] = JsonValue.Create(command.ThresholdKey.Trim());
        }

        if (command.ThresholdValue.HasValue)
        {
            thresholdContext["thresholdValue"] = JsonValue.Create(command.ThresholdValue.Value);
        }

        if (decision.Metadata.TryGetValue("configuredThreshold", out var configuredThreshold))
        {
            thresholdContext["configuredThreshold"] = configuredThreshold?.DeepClone();
        }

        if (decision.Metadata.TryGetValue("approvalTarget", out var approvalTarget))
        {
            thresholdContext["approvalTarget"] = approvalTarget?.DeepClone();
        }

        thresholdContext["toolName"] = JsonValue.Create(command.ToolName);
        thresholdContext["actionType"] = JsonValue.Create(ToolActionTypeValues.Parse(command.ActionType).ToStorageValue());
        thresholdContext["toolExecutionId"] = decision.Audit is null
            ? null
            : JsonValue.Create(decision.Audit.ExecutionId);
        thresholdContext["toolExecutionAttemptId"] = thresholdContext["toolExecutionId"]?.DeepClone();

        if (command.TaskId.HasValue)
        {
            thresholdContext["taskId"] = JsonValue.Create(command.TaskId.Value);
            thresholdContext["originatingTaskId"] = JsonValue.Create(command.TaskId.Value);
        }

        thresholdContext["workflowInstanceId"] = command.WorkflowInstanceId.HasValue ? JsonValue.Create(command.WorkflowInstanceId.Value) : null;
        thresholdContext["delegationAuthorityId"] = command.DelegationAuthorityId.HasValue
            ? JsonValue.Create(command.DelegationAuthorityId.Value)
            : null;

        if (!string.IsNullOrWhiteSpace(command.Scope))
        {
            thresholdContext["scope"] = JsonValue.Create(command.Scope.Trim());
        }

        thresholdContext["sensitiveAction"] = JsonValue.Create(command.SensitiveAction);
        thresholdContext["effectiveAuthorityVersion"] = JsonValue.Create(effectiveAuthority.AuthorityVersion);
        thresholdContext["effectiveAuthorityHash"] = JsonValue.Create(effectiveAuthority.AuthorityHash);
        if (command.FinanceAutonomyContext is not null)
            thresholdContext["financeAutonomy"] = JsonSerializer.SerializeToNode(command.FinanceAutonomyContext);

        CopyDecisionMetadata(decision, thresholdContext, "riskPolicyVersion");
        CopyDecisionMetadata(decision, thresholdContext, "financeApprovalPolicyVersion");
        CopyDecisionMetadata(decision, thresholdContext, "riskClassification");
        CopyDecisionMetadata(decision, thresholdContext, "financeRiskEvaluation");

        if (decision.Metadata.TryGetValue("thresholdEvaluation", out var thresholdEvaluation))
        {
            thresholdContext["thresholdEvaluation"] = thresholdEvaluation?.DeepClone();
        }

        if (decision.Metadata.TryGetValue("executionState", out var executionState))
        {
            thresholdContext["executionState"] = executionState?.DeepClone();
        }

        if (string.Equals(command.ToolName, DocumentPublicationToolNames.Create, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(command.ToolName, DocumentPublicationToolNames.Update, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var key in new[] { "publicationRequestId", "repositoryName", "targetFolderItemId", "targetItemId",
                "fileName", "contentType", "sizeBytes", "contentSha256", "expectedRemoteVersion", "originalEvidenceVersion" })
            {
                if (command.RequestPayload?.TryGetValue(key, out var value) == true)
                    thresholdContext[key] = value?.DeepClone();
            }
            thresholdContext["rationaleSummary"] = JsonValue.Create(
                string.Equals(command.ToolName, DocumentPublicationToolNames.Update, StringComparison.OrdinalIgnoreCase)
                    ? "Replace the reviewed whole file only if its Microsoft version remains unchanged."
                    : "Create one approved file without overwriting an existing repository item.");
        }

        thresholdContext["schemaVersion"] = JsonValue.Create(decision.SchemaVersion);

        if (decision.ApprovalRequirement is not null)
        {
            thresholdContext["approvalRequirement"] = JsonSerializer.SerializeToNode(decision.ApprovalRequirement);
        }

        if (decision.ThresholdEvaluations is not null && decision.ThresholdEvaluations.Count > 0)
        {
            thresholdContext["thresholdEvaluations"] = JsonSerializer.SerializeToNode(decision.ThresholdEvaluations);
        }

        return thresholdContext;
    }

    private static Dictionary<string, JsonNode?> BuildApprovalDecisionChain(
        ExecuteAgentToolCommand command,
        ToolExecutionDecisionDto decision,
        Guid approvalRequestId,
        Guid executionId,
        Guid requestedByUserId,
        AgentEffectiveAuthorityDto effectiveAuthority)
    {
        var steps = new JsonArray
        {
            new JsonObject
            {
                ["step"] = "policy_evaluation",
                ["outcome"] = decision.Outcome,
                ["reasonCodes"] = JsonSerializer.SerializeToNode(decision.ReasonCodes),
                ["evaluatedAtUtc"] = decision.Audit is null
                    ? JsonValue.Create(DateTime.UtcNow)
                    : JsonValue.Create(decision.Audit.EvaluatedAtUtc),
                ["policyVersion"] = decision.Audit?.PolicyVersion,
                ["correlationId"] = decision.Audit?.CorrelationId
            },
            new JsonObject
            {
                ["step"] = "approval_request_created",
                ["outcome"] = "pending",
                ["approvalRequestId"] = approvalRequestId,
                ["requestedByUserId"] = requestedByUserId,
                ["toolName"] = command.ToolName,
                ["actionType"] = ToolActionTypeValues.Parse(command.ActionType).ToStorageValue(),
                ["toolExecutionAttemptId"] = executionId,
                ["scope"] = command.Scope,
                ["taskId"] = command.TaskId.HasValue ? JsonValue.Create(command.TaskId.Value) : null,
                ["originatingTaskId"] = command.TaskId.HasValue ? JsonValue.Create(command.TaskId.Value) : null,
                ["workflowInstanceId"] = command.WorkflowInstanceId.HasValue ? JsonValue.Create(command.WorkflowInstanceId.Value) : null,
                ["delegationAuthorityId"] = command.DelegationAuthorityId.HasValue ? JsonValue.Create(command.DelegationAuthorityId.Value) : null,
                ["effectiveAuthorityVersion"] = effectiveAuthority.AuthorityVersion,
                ["effectiveAuthorityHash"] = effectiveAuthority.AuthorityHash,
                ["riskPolicyVersion"] = TryGetNonEmptyString(decision.Metadata, "riskPolicyVersion"),
                ["financeApprovalPolicyVersion"] = TryGetNonEmptyString(decision.Metadata, "financeApprovalPolicyVersion"),
                ["approvalTarget"] = TryGetNonEmptyString(decision.Metadata, "approvalTarget"),
                ["financeAutonomy"] = command.FinanceAutonomyContext is null
                    ? null
                    : JsonSerializer.SerializeToNode(command.FinanceAutonomyContext)
            }
        };

        var chain = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
        {
            ["schemaVersion"] = JsonValue.Create("2026-04-12"),
            ["approvalRequestId"] = JsonValue.Create(approvalRequestId),
            ["executionId"] = JsonValue.Create(executionId),
            ["toolExecutionAttemptId"] = JsonValue.Create(executionId),
            ["taskId"] = command.TaskId.HasValue ? JsonValue.Create(command.TaskId.Value) : null,
            ["originatingTaskId"] = command.TaskId.HasValue ? JsonValue.Create(command.TaskId.Value) : null,
            ["status"] = JsonValue.Create("pending"),
            ["currentStep"] = JsonValue.Create("approval_request_created"),
            ["effectiveAuthorityVersion"] = JsonValue.Create(effectiveAuthority.AuthorityVersion),
            ["effectiveAuthorityHash"] = JsonValue.Create(effectiveAuthority.AuthorityHash),
            ["riskPolicyVersion"] = decision.Metadata.TryGetValue("riskPolicyVersion", out var riskPolicyVersion) ? riskPolicyVersion?.DeepClone() : null,
            ["financeApprovalPolicyVersion"] = decision.Metadata.TryGetValue("financeApprovalPolicyVersion", out var financeApprovalPolicyVersion) ? financeApprovalPolicyVersion?.DeepClone() : null,
            ["financeAutonomy"] = command.FinanceAutonomyContext is null
                ? null
                : JsonSerializer.SerializeToNode(command.FinanceAutonomyContext),
            ["steps"] = steps
        };

        if (decision.ApprovalRequirement is not null)
        {
            chain["approvalRequirement"] = JsonSerializer.SerializeToNode(decision.ApprovalRequirement);
        }

        if (decision.ThresholdEvaluations is not null && decision.ThresholdEvaluations.Count > 0)
        {
            chain["thresholdEvaluations"] = JsonSerializer.SerializeToNode(decision.ThresholdEvaluations);
        }

        if (decision.Metadata.TryGetValue("approvalRequirementPolicy", out var approvalRequirementPolicy))
        {
            chain["approvalRequirementPolicy"] = approvalRequirementPolicy?.DeepClone();
        }

        return chain;
    }

    private static Dictionary<string, JsonNode?> SerializeDecision(ToolExecutionDecisionDto decision) =>
        ToolExecutionPolicyDecisionJsonSerializer.Serialize(decision);

    private static ToolExecutionResult NormalizeStructuredResult(ToolExecutionResult result, ExecuteAgentToolCommand command)
    {
        var actionType = ToolActionTypeValues.Parse(command.ActionType);

        if (result.Payload is null)
        {
            return ToolExecutionResult.Failed(
                command.ToolName,
                actionType,
                ToolExecutionStatus.Failed.ToStorageValue(),
                "unstructured_tool_response",
                "The tool executor returned no structured payload.");
        }

        ToolActionTypeValues.EnsureSupported(result.ActionType, nameof(result.ActionType));
        return result with
        {
            ToolName = string.IsNullOrWhiteSpace(result.ToolName) ? command.ToolName : result.ToolName.Trim(),
            Status = string.IsNullOrWhiteSpace(result.Status) ? ToolExecutionStatus.Failed.ToStorageValue() : result.Status.Trim(),
            Payload = CloneNodes(result.Payload),
            Metadata = CloneNodes(result.Metadata)
        };
    }

    private static Dictionary<string, JsonNode?> BuildExecutionResultMetadata(
        ExecuteAgentToolCommand command,
        ToolExecutionDecisionDto decision,
        string correlationId,
        Guid executionId,
        Guid? approvalRequestId = null,
        string? userFacingMessage = null,
        string? exceptionType = null)
    {
        var metadata = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
        {
            ["correlationId"] = JsonValue.Create(correlationId),
            ["executionId"] = JsonValue.Create(executionId),
            ["primaryReasonCode"] = string.IsNullOrWhiteSpace(GetPrimaryReasonCode(decision)) ? null : JsonValue.Create(GetPrimaryReasonCode(decision)),
            ["taskId"] = command.TaskId.HasValue ? JsonValue.Create(command.TaskId.Value) : null,
            ["workflowInstanceId"] = command.WorkflowInstanceId.HasValue ? JsonValue.Create(command.WorkflowInstanceId.Value) : null,
            ["policyOutcome"] = JsonValue.Create(decision.Outcome),
            ["policyDecisionSchemaVersion"] = JsonValue.Create(decision.SchemaVersion),
            ["approvalRequestId"] = approvalRequestId.HasValue ? JsonValue.Create(approvalRequestId.Value) : null,
            ["exceptionType"] = string.IsNullOrWhiteSpace(exceptionType) ? null : JsonValue.Create(exceptionType)
        };
        metadata["userFacingMessage"] = string.IsNullOrWhiteSpace(userFacingMessage) ? null : JsonValue.Create(userFacingMessage.Trim());

        return metadata;
    }

    private static JsonObject ToJsonObject(IReadOnlyDictionary<string, JsonNode?> nodes)
    {
        var jsonObject = new JsonObject();
        foreach (var (key, value) in nodes)
        {
            jsonObject[key] = value?.DeepClone();
        }

        return jsonObject;
    }

    private static JsonArray ToJsonArray(IEnumerable<string> values) =>
        new(values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => (JsonNode?)JsonValue.Create(value.Trim()))
            .ToArray());

    private static string BuildAuditRationaleSummary(ToolExecutionDecisionDto decision)
    {
        var primaryReasonCode = GetPrimaryReasonCode(decision);
        return string.IsNullOrWhiteSpace(primaryReasonCode)
            ? "Action blocked by policy before execution."
            : $"Action blocked by policy before execution ({primaryReasonCode}).";
    }

    private static string BuildCallerMessage(ToolExecutionDecisionDto decision)
    {
        if (!string.Equals(decision.Outcome, PolicyDecisionOutcomeValues.Deny, StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(decision.Outcome, PolicyDecisionOutcomeValues.RequireApproval, StringComparison.OrdinalIgnoreCase))
            {
                return GetPrimaryReasonCode(decision) switch
                {
                    PolicyDecisionReasonCodes.SensitiveActionRequiresApproval or PolicyDecisionReasonCodes.ThresholdExceededRequiresApproval
                        => "This sensitive action is pending approval and was not executed.",
                    _ => "This action is pending approval and was not executed."
                };
            }

            return decision.Explanation;
        }

        return GetPrimaryReasonCode(decision) switch
        {
            PolicyDecisionReasonCodes.ToolNotConfigured
                => "This action was blocked by policy because the requested tool could not be identified.",
            PolicyDecisionReasonCodes.ToolExplicitlyDenied or PolicyDecisionReasonCodes.ToolNotPermitted
                => "This action was blocked by policy because the agent is not permitted to use that tool.",
            PolicyDecisionReasonCodes.ScopeNotPermitted or PolicyDecisionReasonCodes.ScopeContextMissing or PolicyDecisionReasonCodes.InvalidCompanyContext or PolicyDecisionReasonCodes.TenantScopeViolation or PolicyDecisionReasonCodes.DataScopeViolation
                => "This action was blocked by policy because the request is outside the agent's allowed company scope.",
            PolicyDecisionReasonCodes.AgentStatusDisallowsExecution
                => "This action was blocked by policy because the agent is not currently allowed to execute tools.",
            PolicyDecisionReasonCodes.AutonomyLevelBlocksAction
                => "This action was blocked by policy because the agent autonomy level does not permit it.",
            PolicyDecisionReasonCodes.InvalidActionType
                => "This action was blocked by policy because the requested action type is not supported.",
            PolicyDecisionReasonCodes.MissingPolicyConfiguration or
            PolicyDecisionReasonCodes.InvalidPolicyConfiguration or
            PolicyDecisionReasonCodes.AmbiguousPolicyConfiguration or
            PolicyDecisionReasonCodes.ThresholdConfigurationMissing or
            PolicyDecisionReasonCodes.ApprovalRouteMissing
                => "This action was blocked by policy because the required guardrail configuration could not be verified.",
            _ => "This action was blocked by policy."
        };
    }

    private static string ResolveBoundaryAuditOutcome(ToolExecutionDecisionDto decision) =>
        decision.Outcome switch
        {
            PolicyDecisionOutcomeValues.Deny => AuditEventOutcomes.Denied,
            PolicyDecisionOutcomeValues.RequireApproval => AuditEventOutcomes.Pending,
            _ => AuditEventOutcomes.Succeeded
        };

    private static string ResolveBoundaryDecisionOutcome(ToolExecutionDecisionDto decision) =>
        string.Equals(decision.Outcome, PolicyDecisionOutcomeValues.Deny, StringComparison.OrdinalIgnoreCase)
            ? AuditBoundaryDecisionOutcomes.DeniedByPolicy
            : AuditBoundaryDecisionOutcomes.InScope;

    private static string? GetPrimaryReasonCode(ToolExecutionDecisionDto decision) =>
        decision.ReasonCodes.FirstOrDefault(static code => !string.IsNullOrWhiteSpace(code));

    private static string? TryGetNonEmptyString(IReadOnlyDictionary<string, JsonNode?> values, string key)
    {
        if (!values.TryGetValue(key, out var node) || node is not JsonValue jsonValue || !jsonValue.TryGetValue<string>(out var text))
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static void CopyDecisionMetadata(
        ToolExecutionDecisionDto decision,
        IDictionary<string, JsonNode?> target,
        string key)
    {
        if (decision.Metadata.TryGetValue(key, out var value)) target[key] = value?.DeepClone();
    }

    private static Dictionary<string, JsonNode?> CloneNodes(IReadOnlyDictionary<string, JsonNode?>? nodes) =>
        nodes is null || nodes.Count == 0
            ? new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
            : nodes.ToDictionary(pair => pair.Key, pair => pair.Value?.DeepClone(), StringComparer.OrdinalIgnoreCase);

    private string CreateCorrelationId(string? requestedCorrelationId)
    {
        if (!string.IsNullOrWhiteSpace(requestedCorrelationId))
        {
            return requestedCorrelationId.Trim();
        }

        return string.IsNullOrWhiteSpace(_correlationContextAccessor.CorrelationId)
            ? System.Diagnostics.Activity.Current?.Id ?? Guid.NewGuid().ToString("N")
            : _correlationContextAccessor.CorrelationId!;
    }

    private string ResolveToolVersion(string toolName) =>
        _companyToolRegistry.TryGetTool(toolName, out var registration) &&
        !string.IsNullOrWhiteSpace(registration.Version)
            ? registration.Version : "unknown";

    private bool IsSensitiveAction(string toolName, bool requestedSensitiveAction) =>
        requestedSensitiveAction ||
        (_companyToolRegistry.TryGetTool(toolName, out var registration) &&
         registration.SensitiveAction && registration.FinanceRiskClassification is null);

    private bool IsTrustedToolApprovalRequired(string toolName) =>
        _companyToolRegistry.TryGetTool(toolName, out var registration) &&
        registration.SensitiveAction && registration.FinanceRiskClassification is null;

    private async Task<FinanceToolRiskEvaluationContext?> ResolveFinanceRiskContextAsync(
        Guid companyId,
        ExecuteAgentToolCommand command,
        CancellationToken cancellationToken)
    {
        if (!_companyToolRegistry.TryGetTool(command.ToolName, out var registration) ||
            registration.FinanceRiskClassification is null)
        {
            return null;
        }

        if (command.ToolName.Equals(FinanceGuardedCommandToolIds.CategorizeTransactions, StringComparison.OrdinalIgnoreCase))
        {
            var items = command.RequestPayload is not null && command.RequestPayload.TryGetValue("items", out var node)
                ? node as JsonArray
                : null;
            var transactionIds = items?.OfType<JsonObject>()
                .Select(item => ReadPayloadGuid(
                    item.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase),
                    "transactionId"))
                .Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToArray() ?? [];
            if (items is null || items.Count < 1 || items.Count > FinanceGuardedCommandContract.MaximumCategorizationBatchSize ||
                transactionIds.Length != items.Count)
                return new FinanceToolRiskEvaluationContext(null, items?.Count ?? 0, null, "categorization_batch", false,
                    "finance_transaction_batch_not_resolved");

            var transactions = await _dbContext.FinanceTransactions.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == companyId && transactionIds.Contains(item.Id))
                .Select(item => new { item.Id, item.Amount })
                .ToArrayAsync(cancellationToken);
            return new FinanceToolRiskEvaluationContext(
                transactions.Sum(item => Math.Abs(item.Amount)), items.Count, "mixed_current_categories",
                "categorization_batch", transactions.Length == transactionIds.Length, "finance_transactions");
        }

        if (!command.ToolName.Equals("categorize_transaction", StringComparison.OrdinalIgnoreCase))
        {
            return new FinanceToolRiskEvaluationContext(
                null, 1, null, null, true, "trusted_finance_tool_registry");
        }

        var transactionId = ReadPayloadGuid(command.RequestPayload, "transactionId");
        var requestedCategory = ReadPayloadString(command.RequestPayload, "category");
        if (!transactionId.HasValue)
        {
            return new FinanceToolRiskEvaluationContext(
                null, 0, null, requestedCategory, false, "finance_transaction_not_resolved");
        }

        var transaction = await _dbContext.FinanceTransactions.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.Id == transactionId.Value)
            .Select(item => new { item.Amount, item.TransactionType })
            .SingleOrDefaultAsync(cancellationToken);
        return transaction is null
            ? new FinanceToolRiskEvaluationContext(
                null, 0, null, requestedCategory, false, "finance_transaction_not_found")
            : new FinanceToolRiskEvaluationContext(
                Math.Abs(transaction.Amount), 1, transaction.TransactionType,
                requestedCategory is null ? null : FinanceTransactionCategories.Normalize(requestedCategory),
                true, "finance_transactions");
    }

    private static Guid? ReadPayloadGuid(IReadOnlyDictionary<string, JsonNode?>? payload, string key)
    {
        if (payload is null || !payload.TryGetValue(key, out var node) || node is not JsonValue value) return null;
        if (value.TryGetValue<Guid>(out var guid) && guid != Guid.Empty) return guid;
        return value.TryGetValue<string>(out var text) && Guid.TryParse(text, out guid) && guid != Guid.Empty ? guid : null;
    }

    private static string? ReadPayloadString(IReadOnlyDictionary<string, JsonNode?>? payload, string key) =>
        payload is not null && payload.TryGetValue(key, out var node) && node is JsonValue value &&
        value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
            ? text.Trim()
            : null;
}
