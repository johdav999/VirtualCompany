using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Chat;
using VirtualCompany.Application.Cockpit;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Briefings;
using VirtualCompany.Application.BackgroundExecution;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Sales;
using VirtualCompany.Application.Support;
using VirtualCompany.Application.Workflows;
using VirtualCompany.Application.GuidedWork;
using VirtualCompany.Infrastructure.BackgroundJobs;
using VirtualCompany.Infrastructure.Observability;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Companies;

public sealed class CompanyOutboxDispatcherOptions
{
    public const string SectionName = "CompanyOutboxDispatcher";

    public bool Enabled { get; set; } = true;
    public int BatchSize { get; set; } = 20;
    public int PollIntervalSeconds { get; set; } = 5;
    public int MaxAttempts { get; set; } = 5;
    public int RetryDelaySeconds { get; set; } = 30;
    public int ClaimTimeoutSeconds { get; set; } = 60;
}

internal sealed class CompanyOutboxEnqueuer : ICompanyOutboxEnqueuer
{
    private static readonly JsonSerializerOptions SerializerOptions = CreateSerializerOptions();
    private readonly VirtualCompanyDbContext _dbContext;
    private readonly ILogger<CompanyOutboxEnqueuer> _logger;
    private readonly IBackgroundExecutionIdentityFactory _identityFactory;

    public CompanyOutboxEnqueuer(
        VirtualCompanyDbContext dbContext,
        IBackgroundExecutionIdentityFactory identityFactory,
        ILogger<CompanyOutboxEnqueuer> logger)
    {
        _dbContext = dbContext;
        _identityFactory = identityFactory;
        _logger = logger;
    }

    public void Enqueue(
        Guid companyId,
        string topic,
        object payload,
        string? correlationId = null,
        DateTime? availableAtUtc = null,
        string? idempotencyKey = null,
        string? messageType = null,
        string? causationId = null,
        IReadOnlyDictionary<string, string?>? headers = null)
    {
        var messageTypeValue = ResolveMessageType(payload, topic, messageType);
        var payloadJson = JsonSerializer.Serialize(payload, SerializerOptions);
        var effectiveCorrelationId = _identityFactory.EnsureCorrelationId(correlationId);
        var normalizedIdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey)
            ? null
            : idempotencyKey.Trim();

        if (normalizedIdempotencyKey is not null && AlreadyQueued(companyId, topic, normalizedIdempotencyKey))
        {
            _logger.LogInformation(
                "Skipped duplicate company outbox message {Topic} for company {CompanyId} with idempotency key {IdempotencyKey}.",
                topic,
                companyId,
                normalizedIdempotencyKey);
            return;
        }

        var outboxMessage = new CompanyOutboxMessage(
            Guid.NewGuid(),
            companyId,
            topic,
            payloadJson,
            correlationId: effectiveCorrelationId,
            messageType: messageTypeValue,
            availableUtc: availableAtUtc,
            idempotencyKey: normalizedIdempotencyKey,
            causationId: causationId,
            headersJson: SerializeHeaders(headers));

        outboxMessage.BindGeneration(TestCompanyExecutionContext.Current is { } execution && execution.CompanyId == companyId ? execution.Generation : 0);
        _dbContext.CompanyOutboxMessages.Add(outboxMessage);

        using var scope = _logger.BeginScope(ExecutionLogScope.ForOutboxMessage(
            outboxMessage.Id,
            outboxMessage.CompanyId,
            outboxMessage.CorrelationId,
            outboxMessage.Topic,
            outboxMessage.MessageType,
            outboxMessage.IdempotencyKey));

        _logger.LogInformation(
            "Enqueued company outbox message {Topic} ({MessageType}) for company {CompanyId}.",
            outboxMessage.Topic,
            outboxMessage.MessageType ?? outboxMessage.Topic,
            outboxMessage.CompanyId);
    }

    private bool AlreadyQueued(Guid companyId, string topic, string idempotencyKey) =>
        _dbContext.CompanyOutboxMessages.Local.Any(x =>
            x.CompanyId == companyId &&
            x.Topic == topic &&
            x.IdempotencyKey == idempotencyKey) ||
        _dbContext.CompanyOutboxMessages
            .AsNoTracking()
            .Any(x =>
                x.CompanyId == companyId &&
                x.Topic == topic &&
                x.IdempotencyKey == idempotencyKey);

    private static string ResolveMessageType(object payload, string topic, string? explicitMessageType)
    {
        if (!string.IsNullOrWhiteSpace(explicitMessageType))
        {
            return explicitMessageType.Trim();
        }

        var payloadType = payload.GetType();
        var typeName = payloadType.FullName;
        return string.IsNullOrWhiteSpace(typeName) || typeName.StartsWith("<>", StringComparison.Ordinal)
            ? topic
            : typeName;
    }

    private static string? SerializeHeaders(IReadOnlyDictionary<string, string?>? headers)
    {
        if (headers is null || headers.Count == 0)
        {
            return null;
        }

        return JsonSerializer.Serialize(headers, SerializerOptions);
    }

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
        return options;
    }
}

internal sealed class CompanyOutboxPermanentException : PermanentBackgroundJobException
{
    public CompanyOutboxPermanentException(string message)
        : base(message)
    {
    }
}

public interface ICompanyOutboxProcessor
{
    Task<int> DispatchPendingAsync(CancellationToken cancellationToken);
}

public sealed class CompanyOutboxProcessor : ICompanyOutboxProcessor
{
    private static readonly JsonSerializerOptions SerializerOptions = CreateSerializerOptions();
    private static readonly Meter Meter = new("VirtualCompany.ExecutiveCockpit.Outbox");
    private static readonly Counter<long> CockpitInvalidationEvents = Meter.CreateCounter<long>("executive_cockpit_invalidation_events");
    private static readonly Histogram<double> CockpitInvalidationDuration = Meter.CreateHistogram<double>("executive_cockpit_invalidation_duration_ms", "ms");
    private static readonly Histogram<double> CockpitInvalidationLag = Meter.CreateHistogram<double>("executive_cockpit_invalidation_lag_ms", "ms");

    private readonly VirtualCompanyDbContext _dbContext;
    private readonly ICompanyInvitationDeliveryDispatcher _invitationDeliveryDispatcher;
    private readonly ICompanyNotificationDispatcher _notificationDispatcher;
    private readonly IInternalWorkflowEventTriggerService _workflowEventTriggerService;
    private readonly IFinanceWorkflowTriggerService _financeWorkflowTriggerService;
    private readonly ISequenceExecutionService _sequenceExecutionService;
    private readonly ITriggerExecutionService _triggerExecutionService;
    private readonly IExecutiveCockpitDashboardCacheInvalidator _cockpitCacheInvalidator;
    private readonly IOptions<CompanyOutboxDispatcherOptions> _options;
    private readonly IBackgroundJobExecutor _backgroundJobExecutor;
    private readonly ILogger<CompanyOutboxProcessor> _logger;
    private readonly IBackgroundExecutionRecorder _backgroundExecutionRecorder;
    private readonly IBackgroundExecutionRetryPolicy _retryPolicy;
    private readonly IBackgroundExecutionIdentityFactory _identityFactory;
    private readonly ICompanyExecutionScopeFactory _companyExecutionScopeFactory;
    private readonly IBriefingUpdateJobProducer _briefingUpdateJobProducer;
    private readonly ISupportMemoryUpdateService? _supportMemory;
    private readonly ISupportReplyDeliveryDispatcher? _supportReplyDelivery;
    private readonly ICustomerInvoiceDeliveryDispatcher? _customerInvoiceDelivery;
    private readonly ICustomerReminderDeliveryDispatcher? _customerReminderDelivery;
    private readonly IHmrcSandboxDispatcher? _hmrcSandbox;
    private readonly IXeroInvoiceExportService? _xeroInvoices;
    private readonly ISalesMeetingInvitationDeliveryDispatcher? _salesMeetingInvitationDelivery;
    private readonly ISalesMeetingChangeDeliveryDispatcher? _salesMeetingChangeDelivery;
    private readonly ISalesMeetingConfirmationDeliveryDispatcher? _salesMeetingConfirmationDelivery;
    private readonly ISalesMeetingTranscriptIngestionDispatcher? _salesMeetingTranscriptIngestion;
    private readonly ISalesMeetingCustomerMinutesDeliveryDispatcher? _salesMeetingCustomerMinutesDelivery;
    private readonly ITeamsCallControlDispatcher? _teamsCallControl;
    private readonly ISalesRoomWorkDispatcher? _salesRoomWork;
    private readonly IGuidedResearchContinuationService? _guidedResearch;
    private readonly ITestCompanyPopulationDispatcher? _testPopulation;
    private readonly ITestCompanySupplierBillDispatcher? _testSupplier;
    private readonly ITestCompanyCustomerInvoiceDispatcher? _testInvoices;
    private readonly ITestCompanyCustomerScenarioDispatcher? _testCustomerScenarios;
    private readonly ICompanyOnboardingDocumentGenerationService? _onboardingDocuments;
    private readonly IDocumentOnboardingService? _documentOnboarding;
    private readonly IPaymentBatchExecutionDispatcher? _paymentExecutionDispatcher;
    private readonly IFinanceAutonomyTriggerService? _financeAutonomyTriggers;
    private readonly IFinanceAutonomyBudgetService? _financeAutonomyBudgets;
    private readonly IDemoTenantExternalSideEffectPolicy? _demoTenantSideEffects;
    private readonly IAuditEventWriter? _auditEventWriter;
    private readonly ICompanyDocumentPublicationService? _documentPublication;
    private readonly IAgentExecutionControlGate? _executionControls;
    private readonly CompanyApprovalRequestService? _reviewedTaskPolicies;
    private readonly IBriefingCadenceService? _briefingCadence;
    private readonly ITestCompanyExternalActionGuard? _testCompanyPolicy;
    private readonly ITestCompanyExecutionBoundary? _testExecution;
    private readonly ITestCompanyAccountingDispatcher? _testAccounting;
    private readonly ISharedAgentChatReplyDispatcher? _sharedAgentChatReplies;
    private readonly IAgentEmailDeliveryDispatcher? _agentEmailDelivery;

    public CompanyOutboxProcessor(
        VirtualCompanyDbContext dbContext,
        ICompanyInvitationDeliveryDispatcher invitationDeliveryDispatcher,
        ICompanyNotificationDispatcher notificationDispatcher,
        ITriggerExecutionService triggerExecutionService,
        IFinanceWorkflowTriggerService financeWorkflowTriggerService,
        ISequenceExecutionService sequenceExecutionService,
        IInternalWorkflowEventTriggerService workflowEventTriggerService,
        IExecutiveCockpitDashboardCacheInvalidator cockpitCacheInvalidator,
        IOptions<CompanyOutboxDispatcherOptions> options,
        IBackgroundJobExecutor backgroundJobExecutor,
        IBackgroundExecutionRecorder backgroundExecutionRecorder,
        IBackgroundExecutionRetryPolicy retryPolicy,
        IBackgroundExecutionIdentityFactory identityFactory,
        ICompanyExecutionScopeFactory companyExecutionScopeFactory,
        IBriefingUpdateJobProducer briefingUpdateJobProducer,
        ILogger<CompanyOutboxProcessor> logger,
        ISupportMemoryUpdateService? supportMemory = null,
        ISupportReplyDeliveryDispatcher? supportReplyDelivery = null,
        ICustomerInvoiceDeliveryDispatcher? customerInvoiceDelivery = null,
        ICustomerReminderDeliveryDispatcher? customerReminderDelivery = null,
        ISalesMeetingInvitationDeliveryDispatcher? salesMeetingInvitationDelivery = null,
        ISalesMeetingChangeDeliveryDispatcher? salesMeetingChangeDelivery = null,
        ISalesMeetingConfirmationDeliveryDispatcher? salesMeetingConfirmationDelivery = null,
        ISalesMeetingTranscriptIngestionDispatcher? salesMeetingTranscriptIngestion = null,
        ISalesMeetingCustomerMinutesDeliveryDispatcher? salesMeetingCustomerMinutesDelivery = null,
        ITeamsCallControlDispatcher? teamsCallControl = null,
        IGuidedResearchContinuationService? guidedResearch = null,
        ICompanyOnboardingDocumentGenerationService? onboardingDocuments = null,
        IPaymentBatchExecutionDispatcher? paymentExecutionDispatcher = null,
        IFinanceAutonomyTriggerService? financeAutonomyTriggers = null,
        IFinanceAutonomyBudgetService? financeAutonomyBudgets = null,
        IDemoTenantExternalSideEffectPolicy? demoTenantSideEffects = null,
        IAuditEventWriter? auditEventWriter = null,
        ICompanyDocumentPublicationService? documentPublication = null,
        ISalesRoomWorkDispatcher? salesRoomWork = null, IAgentExecutionControlGate? executionControls = null,CompanyApprovalRequestService? reviewedTaskPolicies=null, IBriefingCadenceService? briefingCadence = null,
        ITestCompanyExternalActionGuard? testCompanyPolicy = null, ITestCompanyPopulationDispatcher? testPopulation = null,
        ITestCompanySupplierBillDispatcher? testSupplier = null, ITestCompanyCustomerInvoiceDispatcher? testInvoices = null, ITestCompanyExecutionBoundary? testExecution = null, ITestCompanyAccountingDispatcher? testAccounting = null, ITestCompanyCustomerScenarioDispatcher? testCustomerScenarios = null, IHmrcSandboxDispatcher? hmrcSandbox = null, IXeroInvoiceExportService? xeroInvoices = null,
        IDocumentOnboardingService? documentOnboarding = null,
        ISharedAgentChatReplyDispatcher? sharedAgentChatReplies = null,
        IAgentEmailDeliveryDispatcher? agentEmailDelivery = null)
    {
        _sharedAgentChatReplies = sharedAgentChatReplies;
        _agentEmailDelivery = agentEmailDelivery;
        _briefingCadence = briefingCadence;
        _documentOnboarding = documentOnboarding;
        _hmrcSandbox = hmrcSandbox;
        _xeroInvoices = xeroInvoices;
        _testCompanyPolicy = testCompanyPolicy;
        _testExecution = testExecution;
        _testAccounting = testAccounting;
        _testPopulation = testPopulation;
        _testSupplier = testSupplier;
        _testInvoices = testInvoices;
        _testCustomerScenarios = testCustomerScenarios;
        _executionControls = executionControls;
        _reviewedTaskPolicies=reviewedTaskPolicies;
        _salesRoomWork = salesRoomWork;
        _dbContext = dbContext;
        _invitationDeliveryDispatcher = invitationDeliveryDispatcher;
        _notificationDispatcher = notificationDispatcher;
        _triggerExecutionService = triggerExecutionService;
        _financeWorkflowTriggerService = financeWorkflowTriggerService;
        _sequenceExecutionService = sequenceExecutionService;
        _workflowEventTriggerService = workflowEventTriggerService;
        _cockpitCacheInvalidator = cockpitCacheInvalidator;
        _options = options;
        _backgroundJobExecutor = backgroundJobExecutor;
        _backgroundExecutionRecorder = backgroundExecutionRecorder;
        _retryPolicy = retryPolicy;
        _identityFactory = identityFactory;
        _companyExecutionScopeFactory = companyExecutionScopeFactory;
        _briefingUpdateJobProducer = briefingUpdateJobProducer;
        _logger = logger;
        _supportMemory = supportMemory;
        _supportReplyDelivery = supportReplyDelivery;
        _customerInvoiceDelivery = customerInvoiceDelivery;
        _customerReminderDelivery = customerReminderDelivery;
        _salesMeetingInvitationDelivery = salesMeetingInvitationDelivery;
        _salesMeetingChangeDelivery = salesMeetingChangeDelivery;
        _salesMeetingConfirmationDelivery = salesMeetingConfirmationDelivery;
        _salesMeetingTranscriptIngestion = salesMeetingTranscriptIngestion;
        _salesMeetingCustomerMinutesDelivery = salesMeetingCustomerMinutesDelivery;
        _teamsCallControl = teamsCallControl;
        _guidedResearch = guidedResearch;
        _onboardingDocuments = onboardingDocuments;
        _paymentExecutionDispatcher = paymentExecutionDispatcher;
        _financeAutonomyTriggers = financeAutonomyTriggers;
        _financeAutonomyBudgets = financeAutonomyBudgets;
        _demoTenantSideEffects = demoTenantSideEffects;
        _auditEventWriter = auditEventWriter;
        _documentPublication = documentPublication;
    }

    public async Task<int> DispatchPendingAsync(CancellationToken cancellationToken)
    {
        var claimedMessages = await ClaimBatchAsync(cancellationToken);
        var handledCount = 0;
        var processedCount = 0;
        var retryCount = 0;
        var permanentFailureCount = 0;

        if (claimedMessages.Count > 0)
        {
            _logger.LogInformation(
                "Company outbox dispatcher claimed {ClaimedCount} message(s) for processing.",
                claimedMessages.Count);
        }

        foreach (var message in claimedMessages)
        {
            using var tenantScope = _companyExecutionScopeFactory.BeginScope(message.CompanyId);
            Guid? controlAdmission = null;
            try
            {
            if(_executionControls is not null&&message.Topic==ReviewedTaskPolicyMessage.Topic)
            {
                var reviewed=Deserialize<ReviewedTaskPolicyMessage>(message);
                if(reviewed.CompanyId!=message.CompanyId)throw new CompanyOutboxPermanentException("Reviewed task scope does not match its outbox record.");
                var reviewedAttempt=await _dbContext.ToolExecutionAttempts.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x=>x.CompanyId==message.CompanyId&&x.Id==reviewed.AttemptId,cancellationToken)
                    ??throw new CompanyOutboxPermanentException("The reviewed attempt is unavailable.");
                if(await _executionControls.IsPausedAsync(message.CompanyId,reviewedAttempt.AgentId,cancellationToken,reviewedAttempt.TaskId))
                {message.DeferForExecutionPause(DateTime.UtcNow.AddMinutes(1));await _dbContext.SaveChangesAsync(cancellationToken);continue;}
            }
            if(_executionControls is not null && message.Topic==CompanyOutboxTopics.PaymentBatchSubmissionRequested)
            {
                var submission=Deserialize<PaymentBatchSubmissionRequestedMessage>(message);
                if(submission.CompanyId!=message.CompanyId)throw new CompanyOutboxPermanentException("Payment instruction scope does not match its outbox record.");
                var executionRow=await _dbContext.PaymentBatchExecutions.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x=>x.CompanyId==message.CompanyId&&x.Id==submission.ExecutionId,cancellationToken);
                var lastSubmission=await _dbContext.PaymentExecutionAttempts.IgnoreQueryFilters().AsNoTracking()
                    .Where(x=>x.CompanyId==message.CompanyId&&x.ExecutionId==submission.ExecutionId&&x.Operation==PaymentExecutionAttemptOperations.Submit)
                    .OrderByDescending(x=>x.AttemptNumber).Select(x=>x.Outcome).FirstOrDefaultAsync(cancellationToken);
                var safeRetry=executionRow?.Status==PaymentExecutionStatuses.Queued && lastSubmission==PaymentExecutionAttemptOutcomes.RetryableFailure;
                var admissionKey=safeRetry?$"{submission.ExecutionId:D}:{message.AttemptCount}":submission.ExecutionId.ToString("D");
                try {controlAdmission=await _executionControls.AdmitAsync(message.CompanyId,null,"payment_submission",admissionKey,cancellationToken);}
                catch(ExecutionPausedException){message.DeferForExecutionPause(DateTime.UtcNow.AddMinutes(1));await _dbContext.SaveChangesAsync(cancellationToken);continue;}
                catch(ExecutionControlConflictException){message.MarkDiscarded("This payment instruction was already admitted. Use Finance reconciliation before any further provider submission.");await _dbContext.SaveChangesAsync(cancellationToken);continue;}
            }
            if (_executionControls is not null && message.Topic == CompanyOutboxTopics.SupportReplyDeliveryRequested)
            {
                var delivery = Deserialize<SupportReplyDeliveryRequestedMessage>(message);
                if(delivery.CompanyId!=message.CompanyId)throw new CompanyOutboxPermanentException("Support instruction scope does not match its outbox record.");
                if (delivery.Autonomous)
                {
                    var draft = await _dbContext.SupportReplyDrafts.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x=>x.CompanyId==message.CompanyId&&x.Id==delivery.DraftId,cancellationToken)
                        ??throw new CompanyOutboxPermanentException("The owning Support draft is unavailable.");
                    var agentId=draft.CreatedByAgentId;
                    try { controlAdmission = await _executionControls.AdmitAsync(message.CompanyId,agentId,"support_delivery",delivery.IdempotencyKey,cancellationToken); }
                    catch (ExecutionPausedException) { message.DeferForExecutionPause(DateTime.UtcNow.AddMinutes(1)); await _dbContext.SaveChangesAsync(cancellationToken); continue; }
                    catch (ExecutionControlConflictException) { message.MarkDiscarded("This delivery was already admitted. Reconcile the owning Support draft/provider outcome before retrying."); await _dbContext.SaveChangesAsync(cancellationToken); continue; }
                }
            }
            if (_executionControls is not null && message.Topic == AgentMailboxEmailTools.DeliveryRequested)
            {
                var delivery = Deserialize<AgentEmailDeliveryRequested>(message);
                EnsureTenant(delivery.CompanyId, message.CompanyId, "Agent email delivery");
                var agentId = await (from approval in _dbContext.ApprovalRequests.IgnoreQueryFilters().AsNoTracking()
                    join tool in _dbContext.ToolExecutionAttempts.IgnoreQueryFilters().AsNoTracking()
                        on approval.TargetEntityId equals tool.Id
                    where approval.CompanyId == message.CompanyId && approval.Id == delivery.ApprovalRequestId &&
                          approval.TargetEntityType == "action" && tool.CompanyId == message.CompanyId &&
                          tool.ToolName == AgentMailboxEmailTools.SendDraft
                    select (Guid?)tool.AgentId).SingleOrDefaultAsync(cancellationToken);
                if (agentId.HasValue && await _executionControls.IsPausedAsync(message.CompanyId, agentId, cancellationToken))
                {
                    message.DeferForExecutionPause(DateTime.UtcNow.AddMinutes(1));
                    await _dbContext.SaveChangesAsync(cancellationToken);
                    continue;
                }
            }
            }
            catch(CompanyOutboxPermanentException ex)
            {
                message.MarkDiscarded(ex.Message);await _dbContext.SaveChangesAsync(cancellationToken);continue;
            }
            catch(JsonException)
            {
                message.MarkDiscarded("The controlled instruction is malformed. Review its owning record.");await _dbContext.SaveChangesAsync(cancellationToken);continue;
            }
            using var scope = _logger.BeginScope(ExecutionLogScope.ForOutboxMessage(
                message.Id,
                message.CompanyId,
                message.CorrelationId ?? message.ClaimToken,
                message.Topic,
                message.MessageType,
                message.IdempotencyKey));

            var attempt = message.AttemptCount + 1;
            _logger.LogInformation("Dispatching company outbox message {Topic} ({MessageType}) on attempt {Attempt}.", message.Topic, message.MessageType ?? message.Topic, attempt);
            var dispatchIdentity = _identityFactory.FromExisting(
                message.CompanyId,
                message.CorrelationId ?? message.ClaimToken ?? _identityFactory.CreateCorrelationId(),
                message.IdempotencyKey ?? _identityFactory.CreateIdempotencyKey("company-outbox-dispatch", message.CompanyId, message.Id));

            var executionRecord = await _backgroundExecutionRecorder.StartAsync(
                message.CompanyId,
                BackgroundExecutionType.OutboxDispatch,
                BackgroundExecutionRelatedEntityTypes.OutboxMessage,
                message.Id.ToString("N"),
                dispatchIdentity.CorrelationId,
                dispatchIdentity.IdempotencyKey,
                attempt,
                MaxAttempts,
                cancellationToken);
            var retryDelay = _retryPolicy.GetRetryDelay(attempt);

            var execution = await _backgroundJobExecutor.ExecuteAsync(
                new BackgroundJobExecutionContext(
                    $"company-outbox:{message.Topic}",
                    attempt,
                    MaxAttempts,
                    message.CompanyId,
                    dispatchIdentity.CorrelationId,
                    dispatchIdentity.IdempotencyKey,
                    requireCompanyContext: true),
                innerCancellationToken => DispatchWithTestPolicyAuditAsync(message, innerCancellationToken),
                retryDelay,
                cancellationToken);

            if (controlAdmission.HasValue)
                await _executionControls!.AcknowledgeAsync(message.CompanyId,controlAdmission.Value,
                    execution.Outcome is BackgroundJobExecutionOutcome.Succeeded or BackgroundJobExecutionOutcome.IdempotentDuplicate,cancellationToken);

            switch (execution.Outcome)
            {
                case BackgroundJobExecutionOutcome.Succeeded:
                case BackgroundJobExecutionOutcome.IdempotentDuplicate:
                    message.MarkProcessed();
                    _logger.LogInformation(
                        "Dispatched company outbox message {Topic} ({MessageType}) successfully on attempt {Attempt}.",
                        message.Topic,
                        message.MessageType ?? message.Topic,
                        attempt);
                    await _backgroundExecutionRecorder.ApplyOutcomeAsync(executionRecord, execution, null, cancellationToken);
                    await _dbContext.SaveChangesAsync(cancellationToken);
                    handledCount++;
                    processedCount++;
                    break;
                case BackgroundJobExecutionOutcome.RetryScheduled:
                {
                    var nextAttemptAtUtc = DateTime.UtcNow.Add(execution.RetryDelay ?? TimeSpan.Zero);
                    message.ScheduleRetry(nextAttemptAtUtc, ResolveFailureMessage(execution));
                    _logger.LogWarning(
                        "Retry scheduled for company outbox message {Topic} ({MessageType}) after attempt {Attempt}. FailureClassification: {FailureClassification}. Next attempt at {AvailableUtc}.",
                        message.Topic,
                        message.MessageType ?? message.Topic,
                        attempt,
                        execution.FailureClassification,
                        nextAttemptAtUtc);
                    await _backgroundExecutionRecorder.ApplyOutcomeAsync(executionRecord, execution, nextAttemptAtUtc, cancellationToken);
                    await _dbContext.SaveChangesAsync(cancellationToken);
                    await RecordFinanceAutonomyOutboxFailureAsync(message, cancellationToken);
                    retryCount++;
                    break;
                }
                case BackgroundJobExecutionOutcome.Blocked:
                case BackgroundJobExecutionOutcome.PermanentFailure:
                case BackgroundJobExecutionOutcome.RetryExhausted:
                {
                    var failureMessage = ResolveFailureMessage(execution);
                    message.MarkDiscarded(failureMessage);
                    _logger.LogError(
                        "Discarded company outbox message {Topic} ({MessageType}) after attempt {Attempt}. Outcome: {Outcome}. FailureClassification: {FailureClassification}. Error: {ErrorMessage}",
                        message.Topic,
                        message.MessageType ?? message.Topic,
                        attempt,
                        execution.Outcome,
                        execution.FailureClassification,
                        failureMessage);
                    await _backgroundExecutionRecorder.ApplyOutcomeAsync(executionRecord, execution, null, cancellationToken);
                    await _dbContext.SaveChangesAsync(cancellationToken);
                    await RecordFinanceAutonomyOutboxFailureAsync(message, cancellationToken);
                    handledCount++;
                    permanentFailureCount++;
                    break;
                }
            }
        }

        if (claimedMessages.Count > 0)
        {
            _logger.LogInformation(
                "Company outbox dispatcher completed batch. Claimed: {ClaimedCount}, Processed: {ProcessedCount}, RetryScheduled: {RetryCount}, PermanentFailures: {PermanentFailureCount}.",
                claimedMessages.Count,
                processedCount,
                retryCount,
                permanentFailureCount);
        }

        return handledCount;
    }

    private int BatchSize => Math.Max(1, _options.Value.BatchSize);
    private int MaxAttempts => Math.Max(1, _options.Value.MaxAttempts);

    private static string ResolveFailureMessage(BackgroundJobExecutionResult execution) => string.IsNullOrWhiteSpace(execution.ErrorMessage) ? "Unhandled company outbox processing failure." : execution.ErrorMessage;
    private TimeSpan ClaimTimeout => TimeSpan.FromSeconds(Math.Max(5, _options.Value.ClaimTimeoutSeconds));

    private async Task RecordFinanceAutonomyOutboxFailureAsync(CompanyOutboxMessage message,
        CancellationToken cancellationToken)
    {
        if (_financeAutonomyBudgets is null || !IsFinanceAutonomyEventTopic(message.Topic)) return;
        var scopes = (await _dbContext.FinanceAutonomyTriggerCursors.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == message.CompanyId && x.TriggerKind == "event" &&
                    x.Status != FinanceAutonomyTriggerCursorStatus.DeadLettered)
                .Select(x => new { x.AgentId, x.CapabilityId }).ToListAsync(cancellationToken))
            .DistinctBy(x => (x.AgentId, x.CapabilityId)).ToArray();
        foreach (var scope in scopes)
        {
            try
            {
                await _financeAutonomyBudgets.RecordCircuitSignalAsync(message.CompanyId,
                    new(scope.AgentId, scope.CapabilityId, FinanceAutonomyCircuitSignals.AuditOutboxFailure,
                        message.CorrelationId ?? $"finance-outbox:{message.Id:N}",
                        "Repeated Finance autonomy event delivery failures require operator review."), cancellationToken);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception,
                    "Unable to record Finance autonomy outbox failure signal for message {OutboxMessageId}.", message.Id);
            }
        }
    }

    private static bool IsFinanceAutonomyEventTopic(string topic) => topic is
        CompanyOutboxTopics.FinanceUncategorizedTransactionDetected or
        CompanyOutboxTopics.FinanceOverdueReceivableDetected or CompanyOutboxTopics.FinanceCashEvidenceStale or
        CompanyOutboxTopics.FinanceCloseBlockerChanged or CompanyOutboxTopics.FinanceReconciliationFailed or
        CompanyOutboxTopics.FinanceImportFailed or CompanyOutboxTopics.FinanceComplianceObligationExpiring or
        CompanyOutboxTopics.FinanceBackgroundWorkCompleted or CompanyOutboxTopics.FinanceThresholdBreached;

    private async Task<IReadOnlyList<CompanyOutboxMessage>> ClaimBatchAsync(CancellationToken cancellationToken)
    {
        var utcNow = DateTime.UtcNow;
        var claimToken = Guid.NewGuid().ToString("N");
        var claimStaleBeforeUtc = utcNow.Subtract(ClaimTimeout);

        var candidateIds = await _dbContext.CompanyOutboxMessages
            .AsNoTracking()
            .Where(x => x.ProcessedUtc == null &&
                        x.AvailableUtc <= utcNow &&
                        ((x.Status != CompanyOutboxMessageStatus.InProgress &&
                          (x.ClaimedUtc == null || x.ClaimedUtc <= claimStaleBeforeUtc)) ||
                         (x.Status == CompanyOutboxMessageStatus.InProgress &&
                          x.ClaimedUtc != null && x.ClaimedUtc <= claimStaleBeforeUtc)))
            .OrderBy(x => x.AvailableUtc)
            .ThenBy(x => x.CreatedUtc)
            .Take(BatchSize)
            .Select(x => x.Id)
            .ToArrayAsync(cancellationToken);

        if (candidateIds.Length == 0)
        {
            return [];
        }

        // The conditional update is the outbox lease. Competing dispatchers may see
        // the same candidate ids, but only one can move each row to InProgress.
        await _dbContext.CompanyOutboxMessages
            .Where(x => candidateIds.Contains(x.Id) &&
                        x.ProcessedUtc == null &&
                        x.AvailableUtc <= utcNow &&
                        ((x.Status != CompanyOutboxMessageStatus.InProgress &&
                          (x.ClaimedUtc == null || x.ClaimedUtc <= claimStaleBeforeUtc)) ||
                         (x.Status == CompanyOutboxMessageStatus.InProgress &&
                          x.ClaimedUtc != null && x.ClaimedUtc <= claimStaleBeforeUtc)))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.ClaimToken, claimToken)
                .SetProperty(x => x.ClaimedUtc, (DateTime?)utcNow)
                .SetProperty(x => x.Status, CompanyOutboxMessageStatus.InProgress)
                .SetProperty(x => x.LastError, (string?)null),
                cancellationToken);

        // ExecuteUpdate bypasses the change tracker. Detach any messages that were
        // created earlier in this scope so the claimed rows are reloaded with their
        // lease values and can be updated without a stale concurrency token.
        foreach (var entry in _dbContext.ChangeTracker.Entries<CompanyOutboxMessage>().ToArray())
        {
            entry.State = EntityState.Detached;
        }

        return await _dbContext.CompanyOutboxMessages
            .Where(x => x.ClaimToken == claimToken && x.Status == CompanyOutboxMessageStatus.InProgress)
            .OrderBy(x => x.AvailableUtc)
            .ThenBy(x => x.CreatedUtc)
            .ToArrayAsync(cancellationToken);
    }

    private static ProcessFinanceWorkflowTriggerCommand? BuildFinanceWorkflowTriggerCommand(
        CompanyOutboxMessage message,
        PlatformEventEnvelope payload)
    {
        var triggerType = message.Topic switch
        {
            CompanyOutboxTopics.FinanceInvoiceCreated => FinanceWorkflowTriggerTypes.Invoice,
            CompanyOutboxTopics.FinanceBillCreated => FinanceWorkflowTriggerTypes.Bill,
            CompanyOutboxTopics.FinancePaymentCreated => FinanceWorkflowTriggerTypes.Payment,
            CompanyOutboxTopics.FinanceTransactionCreated => FinanceWorkflowTriggerTypes.Cash,
            CompanyOutboxTopics.FinanceSimulationDayAdvanced => FinanceWorkflowTriggerTypes.SimulationDayAdvanced,
            _ => null
        };
        if (triggerType is null)
        {
            return null;
        }

        var sourceEntityVersion = TryReadMetadataString(payload.Metadata, "sourceEntityVersion") ?? payload.EventId;
        var sourceMetadata = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in payload.Metadata)
        {
            sourceMetadata[pair.Key] = pair.Value?.DeepClone();
        }

        sourceMetadata["eventId"] = JsonValue.Create(payload.EventId);
        sourceMetadata["sourceOutboxMessageId"] = JsonValue.Create(message.Id.ToString("N"));
        sourceMetadata["sourceOutboxTopic"] = JsonValue.Create(message.Topic);
        sourceMetadata["sourceOutboxMessageType"] = JsonValue.Create(message.MessageType);
        sourceMetadata["sourceOutboxIdempotencyKey"] = JsonValue.Create(message.IdempotencyKey);

        return new ProcessFinanceWorkflowTriggerCommand(
            payload.CompanyId,
            triggerType,
            payload.SourceEntityType,
            payload.SourceEntityId,
            sourceEntityVersion,
            payload.OccurredAtUtc,
            string.IsNullOrWhiteSpace(payload.CorrelationId) ? message.CorrelationId ?? payload.EventId : payload.CorrelationId,
            payload.EventId,
            message.CausationId ?? payload.EventId,
            message.Id.ToString("N"),
            sourceMetadata);
    }

    private static FinanceAutonomyEventSignal? BuildFinanceAutonomySignal(
        CompanyOutboxMessage message, PlatformEventEnvelope payload)
    {
        var eventType = message.Topic switch
        {
            CompanyOutboxTopics.FinanceUncategorizedTransactionDetected => FinanceAutonomyEventTypes.NewUncategorizedTransaction,
            CompanyOutboxTopics.FinanceOverdueReceivableDetected => FinanceAutonomyEventTypes.OverdueReceivable,
            CompanyOutboxTopics.FinanceCashEvidenceStale => FinanceAutonomyEventTypes.StaleCashEvidence,
            CompanyOutboxTopics.FinanceCloseBlockerChanged => FinanceAutonomyEventTypes.CloseTaskBlockerChanged,
            CompanyOutboxTopics.FinanceReconciliationFailed => FinanceAutonomyEventTypes.ReconciliationFailed,
            CompanyOutboxTopics.FinanceImportFailed => FinanceAutonomyEventTypes.ImportFailed,
            CompanyOutboxTopics.FinanceComplianceObligationExpiring => FinanceAutonomyEventTypes.ComplianceObligationExpiring,
            CompanyOutboxTopics.FinanceBackgroundWorkCompleted => FinanceAutonomyEventTypes.BackgroundWorkCompleted,
            CompanyOutboxTopics.FinanceTransactionCreated when string.Equals(
                TryReadMetadataString(payload.Metadata, "category"), "uncategorized", StringComparison.OrdinalIgnoreCase)
                => FinanceAutonomyEventTypes.NewUncategorizedTransaction,
            CompanyOutboxTopics.FinanceThresholdBreached => NormalizeFinanceThresholdType(
                TryReadMetadataString(payload.Metadata, "breachType")),
            _ => null
        };
        if (eventType is null ||
            (eventType == FinanceAutonomyEventTypes.BackgroundWorkCompleted &&
             payload.SourceEntityType.StartsWith("finance_autonomy", StringComparison.OrdinalIgnoreCase)))
            return null;
        var sourceVersion = TryReadMetadataString(payload.Metadata, "sourceEntityVersion") ?? payload.EventId;
        var content = $"{payload.EventId}|{sourceVersion}|{payload.SourceEntityType}|{payload.SourceEntityId}|{payload.OccurredAtUtc:O}";
        var contentHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
        return new FinanceAutonomyEventSignal(payload.CompanyId, eventType, payload.EventId, sourceVersion,
            payload.SourceEntityType, payload.SourceEntityId, payload.OccurredAtUtc, payload.OccurredAtUtc,
            eventType, contentHash, $"{eventType.Replace('_', ' ')} signal",
            string.IsNullOrWhiteSpace(payload.CorrelationId) ? message.CorrelationId ?? payload.EventId : payload.CorrelationId);
    }

    private static string? NormalizeFinanceThresholdType(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "overdue_receivable" => FinanceAutonomyEventTypes.OverdueReceivable,
        "stale_cash_evidence" => FinanceAutonomyEventTypes.StaleCashEvidence,
        "close_task_blocker_changed" => FinanceAutonomyEventTypes.CloseTaskBlockerChanged,
        "reconciliation_failed" => FinanceAutonomyEventTypes.ReconciliationFailed,
        "import_failed" => FinanceAutonomyEventTypes.ImportFailed,
        "compliance_obligation_expiring" => FinanceAutonomyEventTypes.ComplianceObligationExpiring,
        _ => null
    };

    private async Task DispatchWithTestPolicyAuditAsync(CompanyOutboxMessage message, CancellationToken ct)
    {
        try
        {
            if (_testExecution is null) await DispatchAsync(message, ct);
            else await _testExecution.ExecuteAsync(new(message.CompanyId, message.ExecutionGeneration, Guid.Empty, "outbox:" + message.Id),
                "workflow", token => DispatchAsync(message, token), ct);
        }
        catch (Exception ex) when (ex is TestCompanyException || ex is VirtualCompany.Application.Mailbox.MailboxProviderExecutionException mailbox &&
            mailbox.Code.StartsWith("test_company_", StringComparison.Ordinal))
        {
            var code = ex is TestCompanyException policy ? policy.Code : ((VirtualCompany.Application.Mailbox.MailboxProviderExecutionException)ex).Code;
            if (_auditEventWriter is not null)
            {
                await _auditEventWriter.WriteAsync(new AuditEventWriteRequest(message.CompanyId, AuditActorTypes.System, null,
                    "company.test_external_action_blocked", "company_outbox_message", message.Id.ToString("D"),
                    AuditEventOutcomes.Denied, ex.Message, ["test_company_policy", "provider_boundary"],
                    new Dictionary<string, string?> { ["topic"] = message.Topic, ["reasonCode"] = code }, message.CorrelationId), ct);
                await _dbContext.SaveChangesAsync(ct);
            }
            throw new CompanyOutboxPermanentException($"{code}: {ex.Message}");
        }
    }

    private async Task DispatchAsync(CompanyOutboxMessage message, CancellationToken cancellationToken)
    {
        if (message.CompanyId == Guid.Empty)
        {
            throw new CompanyOutboxPermanentException("Company outbox message is missing tenant context.");
        }

        var isTestCompany = await _dbContext.Companies.AsNoTracking().AnyAsync(x => x.Id == message.CompanyId && x.IsTestCompany, cancellationToken);
        if (isTestCompany)
        {
            var decision = _testCompanyPolicy is null
                ? new TestCompanyActionDecision(false, "test_company_policy_unavailable", "Test company execution policy is unavailable.")
                : await _testCompanyPolicy.EvaluateDispatchAsync(message.CompanyId, TestCompanyOutboxBoundary.Classify(message.Topic), cancellationToken);
            if (!decision.Allowed)
            {
                if (_auditEventWriter is not null)
                {
                    await _auditEventWriter.WriteAsync(new AuditEventWriteRequest(message.CompanyId, "system", null,
                        "company.test_external_action_blocked", "company_outbox_message", message.Id.ToString("D"),
                        AuditEventOutcomes.Denied, decision.Explanation,
                        ["test_company_profile", "company_outbox"], new Dictionary<string, string?>
                        {
                            ["topic"] = message.Topic,
                            ["reasonCode"] = decision.ReasonCode
                        }, message.CorrelationId), cancellationToken);
                    await _dbContext.SaveChangesAsync(cancellationToken);
                }
                throw new CompanyOutboxPermanentException($"{decision.ReasonCode}: {decision.Explanation}");
            }
        }

        if (_demoTenantSideEffects is not null && !isTestCompany)
        {
            var decision = await _demoTenantSideEffects.EvaluateAsync(message.CompanyId, message.Topic, cancellationToken);
            if (!decision.Allowed)
            {
                if (_auditEventWriter is not null)
                {
                    await _auditEventWriter.WriteAsync(new AuditEventWriteRequest(
                        message.CompanyId,
                        "system",
                        null,
                        AuditEventActions.DemoScenarioExternalSideEffectBlocked,
                        "company_outbox_message",
                        message.Id.ToString("D"),
                        AuditEventOutcomes.Denied,
                        decision.Explanation,
                        ["demo_tenant_policy", "company_outbox"],
                        new Dictionary<string, string?>
                        {
                            ["topic"] = message.Topic,
                            ["reasonCode"] = decision.ReasonCode,
                            ["idempotencyKey"] = message.IdempotencyKey
                        },
                        message.CorrelationId), cancellationToken);
                    await _dbContext.SaveChangesAsync(cancellationToken);
                }

                _logger.LogWarning(
                    "Blocked company outbox topic {Topic} for synthetic demo tenant {CompanyId}. ReasonCode: {ReasonCode}.",
                    message.Topic, message.CompanyId, decision.ReasonCode);
                throw new CompanyOutboxPermanentException(decision.Explanation);
            }
        }

        switch (message.Topic)
        {
            case AgentMailboxEmailTools.DeliveryRequested:
            {
                var payload = Deserialize<AgentEmailDeliveryRequested>(message);
                EnsureTenant(payload.CompanyId, message.CompanyId, "Agent email delivery");
                if (_agentEmailDelivery is null)
                    throw new CompanyOutboxPermanentException("Agent email delivery is unavailable.");
                await _agentEmailDelivery.DispatchAsync(payload, cancellationToken);
                break;
            }
            case SharedAgentChatReplyRequested.Topic:
            {
                var payload = Deserialize<SharedAgentChatReplyRequested>(message);
                EnsureTenant(payload.CompanyId, message.CompanyId, "Shared agent reply");
                if (_sharedAgentChatReplies is null)
                    throw new CompanyOutboxPermanentException("Shared agent reply processing is unavailable.");
                await _sharedAgentChatReplies.DispatchAsync(payload, cancellationToken);
                break;
            }
            case LegacyAgentChatActivityNarrationRequested.Topic:
            {
                var payload = Deserialize<LegacyAgentChatActivityNarrationRequested>(message);
                EnsureTenant(payload.CompanyId, message.CompanyId, "Shared agent activity update");
                // Older deployments queued narration. The feed now formats the current work record on read.
                break;
            }
            case TestCompanyCustomerScenarioRequestedMessage.Topic:
                var customerScenario = Deserialize<TestCompanyCustomerScenarioRequestedMessage>(message);
                if (_testCustomerScenarios is null || customerScenario.CompanyId != message.CompanyId || customerScenario.Generation != message.ExecutionGeneration)
                    throw new CompanyOutboxPermanentException("Customer scenario scope, generation or dispatcher is unavailable.");
                await _testCustomerScenarios.ProcessAsync(customerScenario, cancellationToken);
                break;
            case TestCompanyAccountingRequestedMessage.Topic:
                var accounting = Deserialize<TestCompanyAccountingRequestedMessage>(message);
                if (_testAccounting is null || accounting.CompanyId != message.CompanyId || accounting.Generation != message.ExecutionGeneration)
                    throw new CompanyOutboxPermanentException("The accounting test execution context is unavailable or stale.");
                await _testAccounting.ProcessAsync(accounting, cancellationToken);
                break;
            case "company.test_customer_invoice.requested":
                var invoices = Deserialize<TestCompanyCustomerInvoiceRequestedMessage>(message);
                if (_testInvoices is null || invoices.CompanyId != message.CompanyId) throw new CompanyOutboxPermanentException("Customer invoice scope or dispatcher is unavailable.");
                await _testInvoices.ProcessAsync(invoices, cancellationToken);
                break;
            case CompanyOutboxTopics.TestCompanySupplierBillRequested:
                if (_testSupplier is null) throw new CompanyOutboxPermanentException("Supplier scenario dispatcher is unavailable.");
                var supplier = Deserialize<TestCompanySupplierBillRequestedMessage>(message);
                if (supplier.CompanyId != message.CompanyId) throw new CompanyOutboxPermanentException("Supplier scenario company context mismatch.");
                await _testSupplier.ProcessAsync(supplier, cancellationToken);
                break;
            case CompanyOutboxTopics.TestCompanyPopulationRequested:
            {
                var payload = Deserialize<TestCompanyPopulationRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId || _testPopulation is null)
                    throw new CompanyOutboxPermanentException("Population instruction scope or dispatcher is unavailable.");
                await _testPopulation.ProcessAsync(payload, cancellationToken);
                break;
            }
            case ReviewedTaskPolicyMessage.Topic:
            {
                var payload=Deserialize<ReviewedTaskPolicyMessage>(message);
                if(payload.CompanyId!=message.CompanyId)throw new CompanyOutboxPermanentException("Reviewed task scope changed.");
                if(_reviewedTaskPolicies is null)throw new CompanyOutboxPermanentException("Reviewed task execution is unavailable.");
                await _reviewedTaskPolicies.DispatchReviewedTaskPolicyAsync(payload,cancellationToken);
                break;
            }
            case CompanyOutboxTopics.DocumentPublicationDeliveryRequested:
            {
                var payload = Deserialize<DocumentPublicationDeliveryRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId)
                    throw new CompanyOutboxPermanentException("Document publication payload tenant does not match the outbox message tenant.");
                if (_documentPublication is null) throw new InvalidOperationException("Document publication delivery is not configured.");
                await _documentPublication.DispatchAsync(payload.CompanyId, payload.PublicationRequestId, cancellationToken);
                break;
            }
            case ApprovedSupplierBillPosting.Topic:
            {
                var payload = Deserialize<ApprovedSupplierBillPosting>(message);
                EnsureTenant(payload.CompanyId, message.CompanyId, "Supplier bill posting");
                if (_reviewedTaskPolicies is null)
                    throw new CompanyOutboxPermanentException("Approved supplier bill posting is unavailable.");
                await _reviewedTaskPolicies.DispatchSupplierBillPostingAsync(payload, cancellationToken);
                break;
            }
            case ApprovedFinanceWorkflowCommand.Topic:
            {
                var payload = Deserialize<ApprovedFinanceWorkflowCommand>(message);
                EnsureTenant(payload.CompanyId, message.CompanyId, "Finance workflow");
                if (_reviewedTaskPolicies is null)
                    throw new CompanyOutboxPermanentException("The approved Finance workflow is unavailable.");
                await _reviewedTaskPolicies.DispatchFinanceWorkflowAsync(payload, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.PaymentBatchSubmissionRequested:
            {
                var payload = Deserialize<PaymentBatchSubmissionRequestedMessage>(message);
                EnsureTenant(payload.CompanyId, message.CompanyId, "Payment submission");
                EnsurePaymentExecutionDispatcher();
                await _paymentExecutionDispatcher!.DispatchSubmissionAsync(
                    payload with { CorrelationId = payload.CorrelationId ?? message.CorrelationId }, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.PaymentBatchStatusPollRequested:
            {
                var payload = Deserialize<PaymentBatchStatusPollRequestedMessage>(message);
                EnsureTenant(payload.CompanyId, message.CompanyId, "Payment status poll");
                EnsurePaymentExecutionDispatcher();
                await _paymentExecutionDispatcher!.DispatchStatusPollAsync(
                    payload with { CorrelationId = payload.CorrelationId ?? message.CorrelationId }, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.PaymentBatchCancellationRequested:
            {
                var payload = Deserialize<PaymentBatchCancellationRequestedMessage>(message);
                EnsureTenant(payload.CompanyId, message.CompanyId, "Payment cancellation");
                EnsurePaymentExecutionDispatcher();
                await _paymentExecutionDispatcher!.DispatchCancellationAsync(
                    payload with { CorrelationId = payload.CorrelationId ?? message.CorrelationId }, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.PaymentRemittanceDeliveryRequested:
            {
                var payload = Deserialize<PaymentRemittanceDeliveryRequestedMessage>(message);
                EnsureTenant(payload.CompanyId, message.CompanyId, "Payment remittance");
                EnsurePaymentExecutionDispatcher();
                await _paymentExecutionDispatcher!.DispatchRemittanceAsync(
                    payload with { CorrelationId = payload.CorrelationId ?? message.CorrelationId }, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.InvitationDeliveryRequested:
            {
                var payload = Deserialize<CompanyInvitationDeliveryRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId)
                {
                    throw new CompanyOutboxPermanentException("Company invitation outbox payload tenant does not match the outbox message tenant.");
                }

                var correlationId = string.IsNullOrWhiteSpace(payload.CorrelationId)
                    ? message.CorrelationId
                    : payload.CorrelationId;

                await _invitationDeliveryDispatcher.DispatchAsync(
                    payload with { CorrelationId = correlationId },
                    cancellationToken);
                break;
            }
            case CompanyOutboxTopics.NotificationDeliveryRequested:
            {
                var payload = Deserialize<NotificationDeliveryRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId)
                {
                    throw new CompanyOutboxPermanentException("Notification outbox payload tenant does not match the outbox message tenant.");
                }

                await _notificationDispatcher.DispatchAsync(payload with { CorrelationId = payload.CorrelationId ?? message.CorrelationId }, cancellationToken);
                await EnqueueBriefingJobForNotificationAsync(message, payload, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);
                break;
            }
            case CompanyOutboxTopics.BriefingCadenceDeliveryRequested:
            {
                var payload = Deserialize<BriefingCadenceDeliveryRequest>(message);
                if (payload.CompanyId != message.CompanyId) throw new CompanyOutboxPermanentException("Briefing delivery tenant does not match the outbox tenant.");
                await (_briefingCadence ?? throw new InvalidOperationException("Briefing cadence delivery is not configured.")).DeliverAsync(payload, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.SupportMemoryUpdateRequested:
            {
                var payload = Deserialize<SupportMemoryUpdateRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId) throw new CompanyOutboxPermanentException("Support memory payload tenant does not match the outbox message tenant.");
                if (_supportMemory is null) throw new InvalidOperationException("Support memory processing is not configured.");
                await _supportMemory.ProcessJobAsync(payload.CompanyId, payload.JobId, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.SupportReplyDeliveryRequested:
            {
                var payload = Deserialize<SupportReplyDeliveryRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId)
                {
                    throw new CompanyOutboxPermanentException("Support reply payload tenant does not match the outbox message tenant.");
                }

                if (_supportReplyDelivery is null)
                {
                    throw new InvalidOperationException("Support reply delivery is not configured.");
                }

                await _supportReplyDelivery.DispatchAsync(
                    payload with { CorrelationId = payload.CorrelationId ?? message.CorrelationId },
                    cancellationToken);
                break;
            }
            case CompanyOutboxTopics.CustomerInvoiceRenderRequested:
            {
                var payload = Deserialize<CustomerInvoiceRenderRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId) throw new CompanyOutboxPermanentException("Invoice rendering payload tenant does not match the outbox message tenant.");
                if (_customerInvoiceDelivery is null) throw new InvalidOperationException("Customer invoice rendering is not configured.");
                await _customerInvoiceDelivery.RenderAsync(payload.CompanyId, payload.ArtifactId, cancellationToken);
                break;
            }
            case XeroDraftExportMessage.Topic:
            {
                var payload = Deserialize<XeroDraftExportMessage>(message);
                if (payload.CompanyId != message.CompanyId) throw new CompanyOutboxPermanentException("Xero export company mismatch.");
                if (_xeroInvoices is null) throw new InvalidOperationException("Xero invoice export dispatcher is unavailable.");
                await _xeroInvoices.DispatchAsync(payload.CompanyId, payload.WriteId, payload.ApprovalId, cancellationToken);
                break;
            }
            case HmrcSandboxSubmissionMessage.Topic:
            {
                var payload = Deserialize<HmrcSandboxSubmissionMessage>(message);
                if (payload.CompanyId != message.CompanyId) throw new CompanyOutboxPermanentException("HMRC sandbox company mismatch.");
                if (_hmrcSandbox is null) throw new InvalidOperationException("HMRC sandbox dispatcher is unavailable.");
                await _hmrcSandbox.DispatchAsync(payload.CompanyId, payload.SubmissionId, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.CustomerInvoiceEmailDeliveryRequested:
            {
                var payload = Deserialize<CustomerInvoiceEmailDeliveryRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId) throw new CompanyOutboxPermanentException("Invoice delivery payload tenant does not match the outbox message tenant.");
                if (_customerInvoiceDelivery is null) throw new InvalidOperationException("Customer invoice delivery is not configured.");
                await _customerInvoiceDelivery.DeliverAsync(payload.CompanyId, payload.DeliveryId, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.CustomerInvoiceElectronicDeliveryRequested:
            {
                var payload = Deserialize<CustomerInvoiceElectronicDeliveryRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId) throw new CompanyOutboxPermanentException("Electronic invoice delivery payload tenant does not match the outbox message tenant.");
                if (_customerInvoiceDelivery is null) throw new InvalidOperationException("Electronic invoice delivery is not configured.");
                await _customerInvoiceDelivery.DeliverElectronicAsync(payload.CompanyId, payload.DeliveryId,
                    payload.ProviderKey, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.CustomerInvoiceElectronicReconciliationRequested:
            {
                var payload = Deserialize<CustomerInvoiceElectronicReconciliationRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId) throw new CompanyOutboxPermanentException("Electronic invoice reconciliation payload tenant does not match the outbox message tenant.");
                if (_customerInvoiceDelivery is null) throw new InvalidOperationException("Electronic invoice reconciliation is not configured.");
                await _customerInvoiceDelivery.ReconcileElectronicAsync(payload.CompanyId, payload.DeliveryId,
                    payload.ProviderKey, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.CustomerReminderEmailDeliveryRequested:
            {
                var payload = Deserialize<CustomerReminderEmailDeliveryRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId) throw new CompanyOutboxPermanentException("Customer reminder delivery payload tenant does not match the outbox message tenant.");
                if (_customerReminderDelivery is null) throw new InvalidOperationException("Customer reminder delivery is not configured.");
                await _customerReminderDelivery.DeliverAsync(payload.CompanyId, payload.DeliveryId, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.SalesMeetingInvitationDeliveryRequested:
            {
                var payload = Deserialize<SalesMeetingInvitationDeliveryRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId)
                    throw new CompanyOutboxPermanentException("Sales meeting invitation payload tenant does not match the outbox message tenant.");
                if (_salesMeetingInvitationDelivery is null)
                    throw new InvalidOperationException("Sales meeting invitation delivery is not configured.");
                await _salesMeetingInvitationDelivery.DispatchAsync(
                    payload with { CorrelationId = payload.CorrelationId ?? message.CorrelationId },
                    cancellationToken);
                break;
            }
            case CompanyOutboxTopics.SalesMeetingChangeDeliveryRequested:
            {
                var payload = Deserialize<SalesMeetingChangeDeliveryRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId)
                    throw new CompanyOutboxPermanentException("Sales meeting change payload tenant does not match the outbox message tenant.");
                if (_salesMeetingChangeDelivery is null)
                    throw new InvalidOperationException("Sales meeting change delivery is not configured.");
                await _salesMeetingChangeDelivery.DispatchAsync(
                    payload with { CorrelationId = payload.CorrelationId ?? message.CorrelationId },
                    cancellationToken);
                break;
            }
            case CompanyOutboxTopics.SalesMeetingConfirmationDeliveryRequested:
            {
                var payload = Deserialize<SalesMeetingConfirmationDeliveryRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId)
                    throw new CompanyOutboxPermanentException("Sales meeting confirmation payload tenant does not match the outbox message tenant.");
                if (_salesMeetingConfirmationDelivery is null)
                    throw new InvalidOperationException("Sales meeting confirmation delivery is not configured.");
                await _salesMeetingConfirmationDelivery.DispatchAsync(
                    payload with { CorrelationId = payload.CorrelationId ?? message.CorrelationId },
                    cancellationToken);
                break;
            }
            case CompanyOutboxTopics.SalesMeetingTranscriptIngestionRequested:
            {
                var payload = Deserialize<SalesMeetingTranscriptIngestionRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId)
                    throw new CompanyOutboxPermanentException("Sales meeting transcript ingestion payload tenant does not match the outbox message tenant.");
                if (_salesMeetingTranscriptIngestion is null)
                    throw new InvalidOperationException("Sales meeting transcript ingestion is not configured.");
                await _salesMeetingTranscriptIngestion.DispatchAsync(
                    payload with { CorrelationId = payload.CorrelationId ?? message.CorrelationId },
                    cancellationToken);
                break;
            }
            case CompanyOutboxTopics.SalesMeetingCustomerMinutesDeliveryRequested:
            {
                var payload = Deserialize<SalesMeetingCustomerMinutesDeliveryRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId) throw new CompanyOutboxPermanentException("Sales meeting minutes payload tenant does not match the outbox message tenant.");
                if (_salesMeetingCustomerMinutesDelivery is null) throw new InvalidOperationException("Sales meeting minutes delivery is not configured.");
                await _salesMeetingCustomerMinutesDelivery.DispatchAsync(payload with { CorrelationId = payload.CorrelationId ?? message.CorrelationId }, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.SalesBrowserRoomWorkRequested:
            {
                var payload = Deserialize<SalesRoomWorkItem>(message);
                EnsureTenant(payload.CompanyId, message.CompanyId, "Browser room work");
                if (_salesRoomWork is null) throw new InvalidOperationException("Browser room dispatch is not configured.");
                await _salesRoomWork.DispatchAsync(payload, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.TeamsCallControlRequested:
            {
                var payload = Deserialize<TeamsCallControlWorkItem>(message);
                EnsureTenant(payload.CompanyId, message.CompanyId, "Teams call control");
                if (_teamsCallControl is null) throw new InvalidOperationException("Teams call control is not configured.");
                await _teamsCallControl.DispatchAsync(payload with { CorrelationId = payload.CorrelationId ?? message.CorrelationId }, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.TeamsCallCallbackProcessingRequested:
            {
                var payload = Deserialize<TeamsCallCallbackWorkItem>(message);
                EnsureTenant(payload.CompanyId, message.CompanyId, "Teams call callback");
                if (_teamsCallControl is null) throw new InvalidOperationException("Teams call control is not configured.");
                await _teamsCallControl.ProcessCallbackAsync(payload with { CorrelationId = payload.CorrelationId ?? message.CorrelationId }, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.TaskCreated:
            case CompanyOutboxTopics.TaskUpdated:
            case CompanyOutboxTopics.DocumentUploaded:
            case CompanyOutboxTopics.WorkflowStateChanged:
            case CompanyOutboxTopics.FinanceTransactionCreated:
            case CompanyOutboxTopics.FinanceInvoiceCreated:
            case CompanyOutboxTopics.FinanceBillCreated:
            case CompanyOutboxTopics.FinancePaymentCreated:
            case CompanyOutboxTopics.FinanceSimulationDayAdvanced:
            case CompanyOutboxTopics.FinanceThresholdBreached:
            case CompanyOutboxTopics.FinanceUncategorizedTransactionDetected:
            case CompanyOutboxTopics.FinanceOverdueReceivableDetected:
            case CompanyOutboxTopics.FinanceCashEvidenceStale:
            case CompanyOutboxTopics.FinanceCloseBlockerChanged:
            case CompanyOutboxTopics.FinanceReconciliationFailed:
            case CompanyOutboxTopics.FinanceImportFailed:
            case CompanyOutboxTopics.FinanceComplianceObligationExpiring:
            case CompanyOutboxTopics.FinanceBackgroundWorkCompleted:
            case CompanyOutboxTopics.SalesEmailReceived:
            case CompanyOutboxTopics.SalesLeadDetected:
            case CompanyOutboxTopics.SalesLeadQualified:
            case CompanyOutboxTopics.SalesDealWon:
            case CompanyOutboxTopics.SalesDealCreated:
            {
                var payload = Deserialize<PlatformEventEnvelope>(message);
                if (payload.CompanyId != message.CompanyId)
                {
                    throw new CompanyOutboxPermanentException("Platform event outbox payload tenant does not match the outbox message tenant.");
                }

                if (!string.Equals(payload.EventType, message.Topic, StringComparison.OrdinalIgnoreCase))
                {
                    throw new CompanyOutboxPermanentException($"Platform event payload type '{payload.EventType}' does not match outbox topic '{message.Topic}'.");
                }

                var financeTriggerCommand = BuildFinanceWorkflowTriggerCommand(message, payload);
                if (financeTriggerCommand is not null)
                {
                    await _financeWorkflowTriggerService.ProcessAsync(
                        financeTriggerCommand with
                        {
                            CorrelationId = string.IsNullOrWhiteSpace(financeTriggerCommand.CorrelationId) ? message.CorrelationId ?? payload.EventId : financeTriggerCommand.CorrelationId
                        },
                        cancellationToken);
                }
                var autonomySignal = BuildFinanceAutonomySignal(message, payload);
                if (autonomySignal is not null && _financeAutonomyTriggers is not null)
                {
                    var result = await _financeAutonomyTriggers.ProcessEventAsync(autonomySignal,
                        $"company-outbox:{message.Id:N}", cancellationToken);
                    if (result.ReasonCode is FinanceAutonomyTriggerReasonCodes.LeaseUnavailable or
                        FinanceAutonomyTriggerReasonCodes.ProcessingFailed)
                        throw new InvalidOperationException(result.SafeSummary);
                }
                await HandleSalesSequenceStopEventAsync(payload, cancellationToken);
                await _workflowEventTriggerService.HandleAsync(
                    payload with { CorrelationId = string.IsNullOrWhiteSpace(payload.CorrelationId) ? message.CorrelationId ?? payload.EventId : payload.CorrelationId },
                    cancellationToken);
                await InvalidateCockpitAsync(message, payload.SourceEntityType, TryParseGuid(payload.SourceEntityId), cancellationToken);
                await EnqueueBriefingJobForPlatformEventAsync(message, payload, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.ApprovalUpdated:
            case CompanyOutboxTopics.AgentStatusUpdated:
            {
                var payload = Deserialize<PlatformEventEnvelope>(message);
                if (payload.CompanyId != message.CompanyId)
                {
                    throw new CompanyOutboxPermanentException("Cockpit invalidation event payload tenant does not match the outbox message tenant.");
                }

                if (!string.Equals(payload.EventType, message.Topic, StringComparison.OrdinalIgnoreCase))
                {
                    throw new CompanyOutboxPermanentException($"Cockpit invalidation event payload type '{payload.EventType}' does not match outbox topic '{message.Topic}'.");
                }

                await InvalidateCockpitAsync(message, payload.SourceEntityType, TryParseGuid(payload.SourceEntityId), cancellationToken);
                await EnqueueBriefingJobForPlatformEventAsync(message, payload, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.AgentScheduledTriggerExecutionRequested:
            {
                var payload = Deserialize<AgentScheduledTriggerExecutionRequestMessage>(message);
                if (payload.CompanyId != message.CompanyId)
                {
                    throw new CompanyOutboxPermanentException("Agent scheduled trigger outbox payload tenant does not match the outbox message tenant.");
                }

                await _triggerExecutionService.ProcessScheduledTriggerAsync(
                    payload with { CorrelationId = string.IsNullOrWhiteSpace(payload.CorrelationId) ? message.CorrelationId ?? payload.IdempotencyKey : payload.CorrelationId },
                    MaxAttempts,
                    cancellationToken);
                break;
            }
            case CompanyOutboxTopics.GuidedResearchContinuationRequested:
            {
                var payload = Deserialize<GuidedResearchContinuationRequestedMessage>(message);
                if (payload.CompanyId != message.CompanyId)
                    throw new CompanyOutboxPermanentException("Guided research outbox payload tenant does not match the outbox message tenant.");
                if(_guidedResearch is null)throw new CompanyOutboxPermanentException("Guided research continuation is not configured.");
                await _guidedResearch.ProcessAsync(payload with { CorrelationId = string.IsNullOrWhiteSpace(payload.CorrelationId) ? message.CorrelationId : payload.CorrelationId }, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.OnboardingDocumentGenerationRequested:
            {
                var payload=Deserialize<OnboardingDocumentGenerationRequestedMessage>(message);
                if(payload.CompanyId!=message.CompanyId)throw new CompanyOutboxPermanentException("Onboarding document payload tenant does not match the outbox message tenant.");
                if(_onboardingDocuments is null)throw new CompanyOutboxPermanentException("Onboarding document generation is not configured.");
                await _onboardingDocuments.ProcessAsync(payload with { CorrelationId=string.IsNullOrWhiteSpace(payload.CorrelationId)?message.CorrelationId:payload.CorrelationId },cancellationToken);
                break;
            }
            case ClassifyOnboardingDocument.Topic:
            {
                var payload = Deserialize<ClassifyOnboardingDocument>(message);
                if (payload.CompanyId != message.CompanyId || _documentOnboarding is null)
                    throw new CompanyOutboxPermanentException("Invalid document onboarding dispatch.");
                await _documentOnboarding.ProcessAsync(payload, cancellationToken);
                break;
            }
            case DocumentationSourceIndexed.Topic:
            {
                var payload = Deserialize<DocumentationSourceIndexed>(message);
                if (payload.CompanyId != message.CompanyId || _documentOnboarding is null)
                    throw new CompanyOutboxPermanentException("Invalid documentation refresh dispatch.");
                await _documentOnboarding.SourceIndexedAsync(payload, cancellationToken);
                break;
            }
            case CompanyOutboxTopics.InvitationCreated:
            case CompanyOutboxTopics.InvitationResent:
            case CompanyOutboxTopics.InvitationRevoked:
            case CompanyOutboxTopics.InvitationAccepted:
            case CompanyOutboxTopics.MembershipRoleChanged:
                _logger.LogInformation(
                    "Acknowledged company outbox event '{Topic}' ({MessageType}) without external dispatch.",
                    message.Topic,
                    message.MessageType ?? message.Topic);
                break;
            default:
                throw new CompanyOutboxPermanentException($"Unsupported company outbox topic '{message.Topic}'.");
        }
    }

    private void EnsurePaymentExecutionDispatcher()
    {
        if (_paymentExecutionDispatcher is null)
            throw new CompanyOutboxPermanentException("Payment execution dispatch is not configured.");
    }

    private static void EnsureTenant(Guid payloadCompanyId, Guid messageCompanyId, string operation)
    {
        if (payloadCompanyId != messageCompanyId)
            throw new CompanyOutboxPermanentException($"{operation} outbox payload tenant does not match the outbox message tenant.");
    }

    private async Task EnqueueBriefingJobForPlatformEventAsync(
        CompanyOutboxMessage message,
        PlatformEventEnvelope payload,
        CancellationToken cancellationToken)
    {
        var briefingEventType = NormalizeBriefingEventType(payload);
        if (briefingEventType is null)
        {
            return;
        }

        var idempotencyKey = $"briefing-event:{payload.CompanyId:N}:{payload.EventId}";
        var sourceMetadata = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
        {
            ["sourceOutboxMessageId"] = JsonValue.Create(message.Id.ToString("N")),
            ["sourceEventId"] = JsonValue.Create(payload.EventId),
            ["sourceEventType"] = JsonValue.Create(payload.EventType),
            ["sourceEntityType"] = JsonValue.Create(payload.SourceEntityType),
            ["sourceEntityId"] = JsonValue.Create(payload.SourceEntityId),
            ["occurredAtUtc"] = JsonValue.Create(payload.OccurredAtUtc),
            ["payloadRef"] = JsonValue.Create($"company_outbox_messages/{message.Id:N}"),
            ["metadata"] = new JsonObject(payload.Metadata.ToDictionary(x => x.Key, x => x.Value?.DeepClone(), StringComparer.OrdinalIgnoreCase))
        };

        var result = await _briefingUpdateJobProducer.EnqueueEventDrivenAsync(
            payload.CompanyId,
            briefingEventType,
            string.IsNullOrWhiteSpace(payload.CorrelationId) ? message.CorrelationId ?? payload.EventId : payload.CorrelationId,
            idempotencyKey,
            sourceMetadata,
            cancellationToken);

        _logger.LogInformation(
            "Briefing update producer handled supported event {EventType} for company {CompanyId}. JobId={JobId} Created={Created} CorrelationId={CorrelationId}.",
            briefingEventType,
            payload.CompanyId,
            result.JobId,
            result.Created,
            payload.CorrelationId);
    }

    private async Task HandleSalesSequenceStopEventAsync(PlatformEventEnvelope payload, CancellationToken cancellationToken)
    {
        if (string.Equals(payload.EventType, CompanyOutboxTopics.SalesEmailReceived, StringComparison.OrdinalIgnoreCase))
        {
            var contactId = TryReadMetadataGuid(payload.Metadata, "contactId");
            if (contactId is Guid resolvedContactId)
            {
                await _sequenceExecutionService.CancelPendingStepsForContactAsync(
                    payload.CompanyId,
                    resolvedContactId,
                    SalesStopReasons.ReplyReceived,
                    cancellationToken);
                return;
            }

            await _sequenceExecutionService.HandleReplyReceivedAsync(
                payload.CompanyId,
                new OutboundReplyReceived(
                    TryReadMetadataString(payload.Metadata, "providerMessageId") ?? payload.SourceEntityId,
                    TryReadMetadataString(payload.Metadata, "providerThreadId"),
                    TryReadMetadataString(payload.Metadata, "internetMessageId"),
                    TryReadMetadataString(payload.Metadata, "senderEmail") ?? string.Empty,
                    payload.OccurredAtUtc),
                cancellationToken);
        }
        else if (string.Equals(payload.EventType, CompanyOutboxTopics.SalesDealCreated, StringComparison.OrdinalIgnoreCase))
        {
            var dealId = TryReadMetadataGuid(payload.Metadata, "dealId") ?? TryParseGuid(payload.SourceEntityId);
            var contactId = TryReadMetadataGuid(payload.Metadata, "contactId");
            if (dealId is Guid resolvedDealId && contactId is Guid resolvedContactId)
            {
                await _sequenceExecutionService.HandleDealCreatedAsync(
                    payload.CompanyId,
                    resolvedContactId,
                    resolvedDealId,
                    cancellationToken);
            }
        }
    }

    private async Task EnqueueBriefingJobForNotificationAsync(
        CompanyOutboxMessage message,
        NotificationDeliveryRequestedMessage payload,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(payload.NotificationType, CompanyNotificationType.Escalation.ToStorageValue(), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var idempotencyKey = $"briefing-event:{payload.CompanyId:N}:escalation:{payload.DedupeKey}";
        await _briefingUpdateJobProducer.EnqueueEventDrivenAsync(
            payload.CompanyId,
            BriefingUpdateEventTypes.Escalation,
            payload.CorrelationId ?? message.CorrelationId ?? idempotencyKey,
            idempotencyKey,
            new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
            {
                ["sourceOutboxMessageId"] = JsonValue.Create(message.Id.ToString("N")),
                ["sourceEntityType"] = JsonValue.Create(payload.RelatedEntityType),
                ["sourceEntityId"] = payload.RelatedEntityId.HasValue ? JsonValue.Create(payload.RelatedEntityId.Value.ToString("N")) : null,
                ["notificationType"] = JsonValue.Create(payload.NotificationType),
                ["payloadRef"] = JsonValue.Create($"company_outbox_messages/{message.Id:N}")
            },
            cancellationToken);
    }

    private static string? NormalizeBriefingEventType(PlatformEventEnvelope payload)
    {
        if (string.Equals(payload.EventType, CompanyOutboxTopics.TaskUpdated, StringComparison.OrdinalIgnoreCase))
        {
            return BriefingUpdateEventTypes.TaskStatusChanged;
        }

        if (string.Equals(payload.EventType, CompanyOutboxTopics.WorkflowStateChanged, StringComparison.OrdinalIgnoreCase))
        {
            return BriefingUpdateEventTypes.WorkflowStateChanged;
        }

        if (string.Equals(payload.EventType, CompanyOutboxTopics.ApprovalUpdated, StringComparison.OrdinalIgnoreCase))
        {
            return payload.Metadata.TryGetValue("reason", out var reason) &&
                   string.Equals(reason?.GetValue<string>(), "created", StringComparison.OrdinalIgnoreCase)
                ? BriefingUpdateEventTypes.ApprovalRequested
                : BriefingUpdateEventTypes.ApprovalDecision;
        }

        return null;
    }

    private static string? TryReadMetadataString(
        IReadOnlyDictionary<string, JsonNode?> metadata,
        string key)
    {
        foreach (var pair in metadata)
        {
            if (!string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase) ||
                pair.Value is not JsonValue value ||
                !value.TryGetValue<string>(out var text) ||
                string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            return text.Trim();
        }

        return null;
    }

    private static Guid? TryReadMetadataGuid(
        IReadOnlyDictionary<string, JsonNode?> metadata,
        string key)
    {
        var value = TryReadMetadataString(metadata, key);
        return Guid.TryParse(value, out var parsed) ? parsed : null;
    }

    private async Task InvalidateCockpitAsync(
        CompanyOutboxMessage message,
        string? entityType,
        Guid? entityId,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        await _cockpitCacheInvalidator.InvalidateAsync(
            new ExecutiveCockpitCacheInvalidationEvent(
                message.CompanyId,
                message.Topic,
                entityType,
                entityId,
                message.CreatedUtc),
            cancellationToken);
        CockpitInvalidationEvents.Add(
            1,
            new KeyValuePair<string, object?>("trigger", message.Topic));
        CockpitInvalidationDuration.Record(
            stopwatch.Elapsed.TotalMilliseconds,
            new KeyValuePair<string, object?>("trigger", message.Topic));
        CockpitInvalidationLag.Record(
            Math.Max(0, (DateTime.UtcNow - message.CreatedUtc).TotalMilliseconds),
            new KeyValuePair<string, object?>("trigger", message.Topic));
        _logger.LogInformation(
            "Processed executive cockpit cache invalidation for company {CompanyId} from trigger {Trigger} in {ElapsedMilliseconds} ms.",
            message.CompanyId,
            message.Topic,
            stopwatch.Elapsed.TotalMilliseconds);
    }

    private static Guid? TryParseGuid(string? value) =>
        Guid.TryParse(value, out var parsed) ? parsed : null;

    private static T Deserialize<T>(CompanyOutboxMessage message)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(message.PayloadJson, SerializerOptions)
                ?? throw new CompanyOutboxPermanentException($"Company outbox payload for topic '{message.Topic}' is empty.");
        }
        catch (JsonException ex)
        {
            throw new CompanyOutboxPermanentException($"Company outbox payload for topic '{message.Topic}' is invalid JSON: {ex.Message}");
        }
    }

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
        return options;
    }
}

internal sealed class CompanyInvitationDeliveryDispatcher : ICompanyInvitationDeliveryDispatcher
{
    private readonly VirtualCompanyDbContext _dbContext;
    private readonly ICompanyInvitationSender _invitationSender;
    private readonly ILogger<CompanyInvitationDeliveryDispatcher> _logger;
    private readonly IBackgroundExecutionIdentityFactory _identityFactory;

    public CompanyInvitationDeliveryDispatcher(
        VirtualCompanyDbContext dbContext,
        ICompanyInvitationSender invitationSender,
        IBackgroundExecutionIdentityFactory identityFactory,
        ILogger<CompanyInvitationDeliveryDispatcher> logger)
    {
        _dbContext = dbContext;
        _identityFactory = identityFactory;
        _invitationSender = invitationSender;
        _logger = logger;
    }

    public async Task DispatchAsync(CompanyInvitationDeliveryRequestedMessage message, CancellationToken cancellationToken)
    {
        var invitation = await _dbContext.CompanyInvitations
            .Include(x => x.Company)
            .SingleOrDefaultAsync(x => x.CompanyId == message.CompanyId && x.Id == message.InvitationId, cancellationToken)
            ?? throw new CompanyOutboxPermanentException($"Company invitation '{message.InvitationId}' was not found.");

        var correlationId = _identityFactory.EnsureCorrelationId(message.CorrelationId);
        using var scope = _logger.BeginScope(ExecutionLogScope.ForBackground(
            correlationId,
            invitation.CompanyId));

        invitation.SyncExpiration(DateTime.UtcNow);
        if (invitation.Status != CompanyInvitationStatus.Pending)
        {
            if (invitation.HasDeliveredCurrentToken())
            {
                invitation.RecordIgnoredDeliveryAttempt(correlationId, $"Invitation delivery was ignored because invitation status is '{invitation.Status.ToStorageValue()}'.");
            }
            else
            {
                invitation.MarkDeliverySkipped($"Invitation delivery was skipped because invitation status is '{invitation.Status.ToStorageValue()}'.", correlationId);
            }

            _logger.LogInformation("Skipped invitation delivery for invitation {InvitationId} because status is {Status}.", invitation.Id, invitation.Status);
            return;
        }

        if (!string.Equals(invitation.TokenHash, CompanyInvitationTokenHasher.ComputeHash(message.AcceptanceToken), StringComparison.Ordinal))
        {
            invitation.RecordIgnoredDeliveryAttempt(correlationId, "Invitation delivery was ignored because a newer invitation token exists.");
            _logger.LogInformation("Ignored stale invitation delivery message for invitation {InvitationId}.", invitation.Id);
            return;
        }

        if (invitation.HasDeliveredCurrentToken())
        {
            invitation.RecordIgnoredDeliveryAttempt(correlationId, "Invitation delivery was ignored because the current token has already been delivered.");
            _logger.LogInformation("Ignored duplicate invitation delivery for invitation {InvitationId}.", invitation.Id);
            return;
        }

        try
        {
            invitation.MarkDeliveryAttempt(correlationId);

            await _invitationSender.SendAsync(
                message with
                {
                    CompanyName = string.IsNullOrWhiteSpace(message.CompanyName) ? invitation.Company.Name : message.CompanyName,
                    Email = invitation.Email,
                    Role = invitation.Role,
                    ExpiresAtUtc = invitation.ExpiresAtUtc,
                    CorrelationId = correlationId
                },
                cancellationToken);

            invitation.MarkDelivered(correlationId);
            _logger.LogInformation("Delivered invitation {InvitationId} for company {CompanyId}.", invitation.Id, invitation.CompanyId);
        }
        catch (Exception ex)
        {
            invitation.MarkDeliveryFailed(string.IsNullOrWhiteSpace(ex.Message) ? "Invitation delivery failed." : ex.Message, correlationId);
            throw;
        }
    }
}

internal sealed class CompanyNotificationDispatcher : ICompanyNotificationDispatcher
{
    private readonly VirtualCompanyDbContext _dbContext;
    private readonly ILogger<CompanyNotificationDispatcher> _logger;

    public CompanyNotificationDispatcher(
        VirtualCompanyDbContext dbContext,
        ILogger<CompanyNotificationDispatcher> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    public async Task DispatchAsync(NotificationDeliveryRequestedMessage message, CancellationToken cancellationToken)
    {
        if (message.CompanyId == Guid.Empty)
        {
            throw new CompanyOutboxPermanentException("Notification payload is missing tenant context.");
        }

        if (string.IsNullOrWhiteSpace(message.DedupeKey))
        {
            throw new CompanyOutboxPermanentException("Notification payload is missing a deduplication key.");
        }

        var notificationType = ParseNotificationType(message.NotificationType);
        var priority = CompanyNotificationPriorityValues.Parse(message.Priority);
        var recipients = await ResolveRecipientsAsync(message, cancellationToken);
        var createdCount = 0;
        var pendingDedupeKeys = new List<string>();

        foreach (var userId in recipients)
        {
            var dedupeKey = $"{message.DedupeKey}:{userId:N}";
            var exists = await _dbContext.CompanyNotifications
                .AnyAsync(x => x.CompanyId == message.CompanyId && x.UserId == userId && x.DedupeKey == dedupeKey, cancellationToken);
            if (exists)
            {
                continue;
            }

            pendingDedupeKeys.Add(dedupeKey);
            createdCount++;
            _dbContext.CompanyNotifications.Add(new CompanyNotification(
                Guid.NewGuid(),
                message.CompanyId,
                userId,
                notificationType,
                priority,
                message.Title,
                message.Body,
                message.RelatedEntityType,
                message.RelatedEntityId,
                message.ActionUrl,
                message.MetadataJson,
                dedupeKey,
                message.BriefingId));
        }

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            if (!await AllPendingNotificationsAlreadyExistAsync(message.CompanyId, pendingDedupeKeys, cancellationToken))
            {
                throw;
            }

            DetachPendingNotifications();
            _logger.LogInformation(
                ex,
                "Treated duplicate notification delivery for {NotificationType} in company {CompanyId} as idempotent success.",
                message.NotificationType,
                message.CompanyId);
        }

        _logger.LogInformation(
            "Created {NotificationCount} in-app notification(s) for {NotificationType} in company {CompanyId}.",
            createdCount,
            message.NotificationType,
            message.CompanyId);

        void DetachPendingNotifications()
        {
            foreach (var entry in _dbContext.ChangeTracker.Entries<CompanyNotification>().Where(x => x.State == EntityState.Added).ToList())
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    private async Task<bool> AllPendingNotificationsAlreadyExistAsync(Guid companyId, IReadOnlyCollection<string> dedupeKeys, CancellationToken cancellationToken) =>
        dedupeKeys.Count == 0 || await _dbContext.CompanyNotifications.IgnoreQueryFilters().CountAsync(x => x.CompanyId == companyId && dedupeKeys.Contains(x.DedupeKey), cancellationToken) == dedupeKeys.Distinct(StringComparer.Ordinal).Count();

    private async Task<IReadOnlyList<Guid>> ResolveRecipientsAsync(NotificationDeliveryRequestedMessage message, CancellationToken cancellationToken)
    {
        if (message.RecipientUserId is Guid recipientUserId && recipientUserId != Guid.Empty)
        {
            var isActive = await _dbContext.CompanyMemberships
                .IgnoreQueryFilters()
                .AnyAsync(x => x.CompanyId == message.CompanyId && x.UserId == recipientUserId && x.Status == CompanyMembershipStatus.Active, cancellationToken);
            return isActive ? [recipientUserId] : [];
        }

        var query = _dbContext.CompanyMemberships
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x => x.CompanyId == message.CompanyId && x.Status == CompanyMembershipStatus.Active && x.UserId.HasValue);

        if (CompanyMembershipRoles.TryParse(message.RecipientRole, out var role))
        {
            query = query.Where(x => x.Role == role || x.Role == CompanyMembershipRole.Owner || x.Role == CompanyMembershipRole.Admin);
        }
        else
        {
            query = query.Where(x => x.Role == CompanyMembershipRole.Owner || x.Role == CompanyMembershipRole.Admin);
        }

        return await query.Select(x => x.UserId!.Value).Distinct().ToListAsync(cancellationToken);
    }

    private static CompanyNotificationType ParseNotificationType(string value) =>
        value.Trim().ToLowerInvariant() switch
        {
            "approval_requested" => CompanyNotificationType.ApprovalRequested,
            "escalation" => CompanyNotificationType.Escalation,
            "workflow_failure" => CompanyNotificationType.WorkflowFailure,
            "briefing_available" => CompanyNotificationType.BriefingAvailable,
            "accountant_collaboration" => CompanyNotificationType.AccountantCollaboration,
            _ => throw new CompanyOutboxPermanentException($"Unsupported notification type '{value}'.")
        };
}

internal sealed class LoggingCompanyInvitationSender : ICompanyInvitationSender
{
    private readonly ILogger<LoggingCompanyInvitationSender> _logger;

    public LoggingCompanyInvitationSender(ILogger<LoggingCompanyInvitationSender> logger)
    {
        _logger = logger;
    }

    public Task<CompanyInvitationSendResult> SendAsync(CompanyInvitationDeliveryRequestedMessage invitation, CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Simulated invitation delivery for invitation {InvitationId}, company {CompanyId}, email {Email}, role {Role}, correlation {CorrelationId}.",
            invitation.InvitationId,
            invitation.CompanyId,
            invitation.Email,
            invitation.Role.ToStorageValue(),
            invitation.CorrelationId);

        return Task.FromResult(new CompanyInvitationSendResult($"log:{invitation.InvitationId:N}"));
    }
}

internal sealed class CompanyOutboxDispatcherBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _serviceScopeFactory;
    private readonly IOptions<CompanyOutboxDispatcherOptions> _options;
    private readonly ILogger<CompanyOutboxDispatcherBackgroundService> _logger;

    public CompanyOutboxDispatcherBackgroundService(
        IServiceScopeFactory serviceScopeFactory,
        IOptions<CompanyOutboxDispatcherOptions> options,
        ILogger<CompanyOutboxDispatcherBackgroundService> logger)
    {
        _serviceScopeFactory = serviceScopeFactory;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Value.Enabled)
        {
            _logger.LogInformation("Company outbox dispatcher is disabled.");
            return;
        }

        var pollInterval = TimeSpan.FromSeconds(Math.Max(1, _options.Value.PollIntervalSeconds));
        var batchSize = Math.Max(1, _options.Value.BatchSize);

        _logger.LogInformation(
            "Company outbox dispatcher started with batch size {BatchSize}, poll interval {PollIntervalSeconds} seconds, max attempts {MaxAttempts}, and retry base delay {RetryDelaySeconds} seconds.",
            batchSize,
            pollInterval.TotalSeconds,
            Math.Max(1, _options.Value.MaxAttempts),
            Math.Max(0, _options.Value.RetryDelaySeconds));

        while (!stoppingToken.IsCancellationRequested)
        {
            var executionCorrelationId = Guid.NewGuid().ToString("N");
            using var scope = _logger.BeginScope(ExecutionLogScope.ForBackground(executionCorrelationId));

            try
            {
                using var serviceScope = _serviceScopeFactory.CreateScope();
                var processor = serviceScope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>();
                var handledCount = await processor.DispatchPendingAsync(stoppingToken);
                if (handledCount > 0)
                {
                    _logger.LogInformation("Company outbox dispatcher processed {HandledCount} message(s) in the current cycle.", handledCount);
                }

                if (handledCount < batchSize)
                {
                    await Task.Delay(pollInterval, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Company outbox dispatcher loop failed.");
                await Task.Delay(pollInterval, stoppingToken);
            }
        }

        _logger.LogInformation("Company outbox dispatcher stopped.");
    }
}
