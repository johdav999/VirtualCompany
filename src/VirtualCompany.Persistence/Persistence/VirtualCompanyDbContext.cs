using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Cockpit;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Persistence;

public sealed partial class VirtualCompanyDbContext : DbContext
{
    public DbSet<SalesCapacityProposalRevision> SalesCapacityProposalRevisions => Set<SalesCapacityProposalRevision>();
    public DbSet<MonthlyReviewSnapshot> MonthlyReviewSnapshots => Set<MonthlyReviewSnapshot>();
    public DbSet<MarketingBudgetProposalRevision> MarketingBudgetProposalRevisions => Set<MarketingBudgetProposalRevision>();
    public DbSet<FinanceForecastRevision> FinanceForecastRevisions => Set<FinanceForecastRevision>();
    public DbSet<FinanceVarianceExplanation> FinanceVarianceExplanations => Set<FinanceVarianceExplanation>();
    public DbSet<SupportCapacityProposalRevision> SupportCapacityProposalRevisions => Set<SupportCapacityProposalRevision>();
    public DbSet<SupportIssueGroupingRevision> SupportIssueGroupingRevisions => Set<SupportIssueGroupingRevision>();
    public DbSet<TaskTypePolicy> TaskTypePolicies => Set<TaskTypePolicy>();
    public DbSet<AgentExecutionControl> AgentExecutionControls => Set<AgentExecutionControl>();
    public DbSet<AgentExecutionControlCommand> AgentExecutionControlCommands => Set<AgentExecutionControlCommand>();
    public DbSet<AgentExecutionAdmission> AgentExecutionAdmissions => Set<AgentExecutionAdmission>();
    public DbSet<TaskTypePolicyRevision> TaskTypePolicyRevisions => Set<TaskTypePolicyRevision>();
    private readonly ICompanyContextAccessor? _companyContextAccessor;
    private readonly IExecutiveCockpitDashboardCacheInvalidator? _dashboardCacheInvalidator;
    private readonly TimeProvider _supportClock;

    public VirtualCompanyDbContext(
        DbContextOptions<VirtualCompanyDbContext> options,
        ICompanyContextAccessor? companyContextAccessor = null,
        IExecutiveCockpitDashboardCacheInvalidator? dashboardCacheInvalidator = null,
        TimeProvider? clock = null)
        : base(options)
    {
        _companyContextAccessor = companyContextAccessor;
        _dashboardCacheInvalidator = dashboardCacheInvalidator;
        _supportClock = clock ?? TimeProvider.System;
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.ReplaceService<IMigrationsAssembly, CompositeMigrationsAssembly>();

    public DbSet<User> Users => Set<User>();
    public DbSet<UserPreference> UserPreferences => Set<UserPreference>();
    public DbSet<UserPreferenceChange> UserPreferenceChanges => Set<UserPreferenceChange>();
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<TestCompanyRun> TestCompanyRuns => Set<TestCompanyRun>();
    public DbSet<TestCompanyExecutionAttempt> TestCompanyExecutionAttempts => Set<TestCompanyExecutionAttempt>();
    public DbSet<TestCompanyRunStep> TestCompanyRunSteps => Set<TestCompanyRunStep>();
    public DbSet<TestCompanyRunRecord> TestCompanyRunRecords => Set<TestCompanyRunRecord>();
    public DbSet<TestCompanyProfile> TestCompanyProfiles => Set<TestCompanyProfile>();
    public DbSet<TestCompanyResetPreview> TestCompanyResetPreviews => Set<TestCompanyResetPreview>();
    public DbSet<TestCompanyResetOperation> TestCompanyResetOperations => Set<TestCompanyResetOperation>();
    public DbSet<TestCompanyMailboxResetBarrier> TestCompanyMailboxResetBarriers => Set<TestCompanyMailboxResetBarrier>();
    public DbSet<TestCompanyActionPolicy> TestCompanyActionPolicies => Set<TestCompanyActionPolicy>();
    public DbSet<TestCompanyApprovedRecipient> TestCompanyApprovedRecipients => Set<TestCompanyApprovedRecipient>();
    public DbSet<TestCompanyApprovedConnection> TestCompanyApprovedConnections => Set<TestCompanyApprovedConnection>();
    public DbSet<DemoScenarioRun> DemoScenarioRuns => Set<DemoScenarioRun>();
    public DbSet<DemoScenarioCommandExecution> DemoScenarioCommandExecutions => Set<DemoScenarioCommandExecution>();
    public DbSet<CompanyMembership> CompanyMemberships => Set<CompanyMembership>();
    public DbSet<CompanyResponsibilityAssignment> CompanyResponsibilityAssignments => Set<CompanyResponsibilityAssignment>();
    public DbSet<CompanyInvitation> CompanyInvitations => Set<CompanyInvitation>();
    public DbSet<CompanyOutboxMessage> CompanyOutboxMessages => Set<CompanyOutboxMessage>();
    public DbSet<BackgroundExecution> BackgroundExecutions => Set<BackgroundExecution>();
    public DbSet<BackgroundExecutionAttempt> BackgroundExecutionAttempts => Set<BackgroundExecutionAttempt>();
    public DbSet<ActivityEvent> ActivityEvents => Set<ActivityEvent>();
    public DbSet<ExecutionExceptionRecord> ExecutionExceptionRecords => Set<ExecutionExceptionRecord>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<CompanyOwnedNote> CompanyNotes => Set<CompanyOwnedNote>();
    public DbSet<CompanySetupTemplate> CompanySetupTemplates => Set<CompanySetupTemplate>();
    public DbSet<CompanyKnowledgeDocument> CompanyKnowledgeDocuments => Set<CompanyKnowledgeDocument>();
    public DbSet<CompanyDocumentRepositoryConnection> CompanyDocumentRepositoryConnections => Set<CompanyDocumentRepositoryConnection>();
    public DbSet<CompanyDocumentRepositoryAgentGrant> CompanyDocumentRepositoryAgentGrants => Set<CompanyDocumentRepositoryAgentGrant>();
    public DbSet<CompanyDocumentRepositoryOnboardingSession> CompanyDocumentRepositoryOnboardingSessions => Set<CompanyDocumentRepositoryOnboardingSession>();
    public DbSet<CompanyDocumentRepositoryProvisioning> CompanyDocumentRepositoryProvisionings => Set<CompanyDocumentRepositoryProvisioning>();
    public DbSet<CompanyDocumentRepositoryProvisioningAgent> CompanyDocumentRepositoryProvisioningAgents => Set<CompanyDocumentRepositoryProvisioningAgent>();
    public DbSet<CompanyDocumentRepositoryImportJob> CompanyDocumentRepositoryImportJobs => Set<CompanyDocumentRepositoryImportJob>();
    public DbSet<CompanyDocumentRepositoryImportItem> CompanyDocumentRepositoryImportItems => Set<CompanyDocumentRepositoryImportItem>();
    public DbSet<CompanyKnowledgeDocumentRemoteSource> CompanyKnowledgeDocumentRemoteSources => Set<CompanyKnowledgeDocumentRemoteSource>();
    public DbSet<CompanyDocumentRepositorySynchronizationJob> CompanyDocumentRepositorySynchronizationJobs => Set<CompanyDocumentRepositorySynchronizationJob>();
    public DbSet<CompanyDocumentRepositoryTrackedItem> CompanyDocumentRepositoryTrackedItems => Set<CompanyDocumentRepositoryTrackedItem>();
    public DbSet<CompanyDocumentPublicationRequest> CompanyDocumentPublicationRequests => Set<CompanyDocumentPublicationRequest>();
    public DbSet<AgentTemplate> AgentTemplates => Set<AgentTemplate>();
    public DbSet<CompanyKnowledgeChunk> CompanyKnowledgeChunks => Set<CompanyKnowledgeChunk>();
    public DbSet<Agent> Agents => Set<Agent>();
    public DbSet<CompanyGoal> CompanyGoals => Set<CompanyGoal>();
    public DbSet<CompanyOperatingConfiguration> CompanyOperatingConfigurations => Set<CompanyOperatingConfiguration>();
    public DbSet<OperatingCycle> OperatingCycles => Set<OperatingCycle>();
    public DbSet<CollaborationContribution> CollaborationContributions => Set<CollaborationContribution>();
    public DbSet<CollaborationExecutionLease> CollaborationExecutionLeases => Set<CollaborationExecutionLease>();
    public DbSet<CollaborationArtifactHandoff> CollaborationArtifactHandoffs => Set<CollaborationArtifactHandoff>();
    public DbSet<OperatingPlan> OperatingPlans => Set<OperatingPlan>();
    public DbSet<OperatingInitiative> OperatingInitiatives => Set<OperatingInitiative>();
    public DbSet<OperatingPlanDependency> OperatingPlanDependencies => Set<OperatingPlanDependency>();
    public DbSet<OperatingDecision> OperatingDecisions => Set<OperatingDecision>();
    public DbSet<OperatingValidationResult> OperatingValidationResults => Set<OperatingValidationResult>();
    public DbSet<OperatingReview> OperatingReviews => Set<OperatingReview>();
    public DbSet<OperatingDispatch> OperatingDispatches => Set<OperatingDispatch>();
    public DbSet<OperatingInitiativeCollaborator> OperatingInitiativeCollaborators => Set<OperatingInitiativeCollaborator>();
    public DbSet<OperatingEvent> OperatingEvents => Set<OperatingEvent>();
    public DbSet<OperatingCycleRequest> OperatingCycleRequests => Set<OperatingCycleRequest>();
    public DbSet<CompanyOperatingLease> CompanyOperatingLeases => Set<CompanyOperatingLease>();
    public DbSet<OperatingSnapshot> OperatingSnapshots => Set<OperatingSnapshot>();
    public DbSet<ToolExecutionAttempt> ToolExecutionAttempts => Set<ToolExecutionAttempt>();
    public DbSet<FinanceConversationRun> FinanceConversationRuns => Set<FinanceConversationRun>();
    public DbSet<FinanceConversationRunStep> FinanceConversationRunSteps => Set<FinanceConversationRunStep>();
    public DbSet<FinanceConversationRunRevision> FinanceConversationRunRevisions => Set<FinanceConversationRunRevision>();
    public DbSet<FinanceConversationRunAttempt> FinanceConversationRunAttempts => Set<FinanceConversationRunAttempt>();
    public DbSet<FinanceAgentDelegationAuthority> FinanceAgentDelegationAuthorities => Set<FinanceAgentDelegationAuthority>();
    public DbSet<FinanceAutonomyGrant> FinanceAutonomyGrants => Set<FinanceAutonomyGrant>();
    public DbSet<FinanceAutonomyGrantVersion> FinanceAutonomyGrantVersions => Set<FinanceAutonomyGrantVersion>();
    public DbSet<FinanceAutonomyControl> FinanceAutonomyControls => Set<FinanceAutonomyControl>();
    public DbSet<AgentScheduledTrigger> AgentScheduledTriggers => Set<AgentScheduledTrigger>();
    public DbSet<TriggerExecutionAttempt> TriggerExecutionAttempts => Set<TriggerExecutionAttempt>();
    public DbSet<AgentScheduledTriggerEnqueueWindow> AgentScheduledTriggerEnqueueWindows => Set<AgentScheduledTriggerEnqueueWindow>();
    public DbSet<WorkTask> WorkTasks => Set<WorkTask>();
    public DbSet<AgentTaskCreationDedupeRecord> AgentTaskCreationDedupeRecords => Set<AgentTaskCreationDedupeRecord>();
    public DbSet<ApprovalRequest> ApprovalRequests => Set<ApprovalRequest>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ApprovalTask> ApprovalTasks => Set<ApprovalTask>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<ConversationTaskLink> ConversationTaskLinks => Set<ConversationTaskLink>();
    public DbSet<GuidedWorkSession> GuidedWorkSessions => Set<GuidedWorkSession>();
    public DbSet<GuidedDraftField> GuidedDraftFields => Set<GuidedDraftField>();
    public DbSet<GuidedSessionOperation> GuidedSessionOperations => Set<GuidedSessionOperation>();
    public DbSet<GuidedVoiceBinding> GuidedVoiceBindings => Set<GuidedVoiceBinding>();
    public DbSet<CompanyBriefing> CompanyBriefings => Set<CompanyBriefing>();
    public DbSet<CompanyBriefingSection> CompanyBriefingSections => Set<CompanyBriefingSection>();
    public DbSet<CompanyBriefingContribution> CompanyBriefingContributions => Set<CompanyBriefingContribution>();
    public DbSet<CompanyBriefingDeliveryPreference> CompanyBriefingDeliveryPreferences => Set<CompanyBriefingDeliveryPreference>();
    public DbSet<BriefingCadenceDelivery> BriefingCadenceDeliveries => Set<BriefingCadenceDelivery>();
    public DbSet<CompanyBriefingSeverityRule> CompanyBriefingSeverityRules => Set<CompanyBriefingSeverityRule>();
    public DbSet<UserBriefingPreference> UserBriefingPreferences => Set<UserBriefingPreference>();
    public DbSet<TenantBriefingDefault> TenantBriefingDefaults => Set<TenantBriefingDefault>();
    public DbSet<CompanyBriefingUpdateJob> CompanyBriefingUpdateJobs => Set<CompanyBriefingUpdateJob>();
    public DbSet<CompanyNotification> CompanyNotifications => Set<CompanyNotification>();
    public DbSet<ProactiveMessage> ProactiveMessages => Set<ProactiveMessage>();
    public DbSet<ProactiveMessagePolicyDecision> ProactiveMessagePolicyDecisions => Set<ProactiveMessagePolicyDecision>();
    public DbSet<ApprovalStep> ApprovalSteps => Set<ApprovalStep>();
    public DbSet<WorkflowDefinition> WorkflowDefinitions => Set<WorkflowDefinition>();
    public DbSet<WorkflowTrigger> WorkflowTriggers => Set<WorkflowTrigger>();
    public DbSet<WorkflowInstance> WorkflowInstances => Set<WorkflowInstance>();
    public DbSet<ProcessedWorkflowTriggerEvent> ProcessedWorkflowTriggerEvents => Set<ProcessedWorkflowTriggerEvent>();
    public DbSet<WorkflowException> WorkflowExceptions => Set<WorkflowException>();
    public DbSet<ConditionTriggerEvaluation> ConditionTriggerEvaluations => Set<ConditionTriggerEvaluation>();
    public DbSet<MemoryItem> MemoryItems => Set<MemoryItem>();
    public DbSet<CustomerMemoryProfile> CustomerMemoryProfiles => Set<CustomerMemoryProfile>();
    public DbSet<CustomerMemoryProfileConversation> CustomerMemoryProfileConversations => Set<CustomerMemoryProfileConversation>();
    public DbSet<CustomerMemoryProfileDeal> CustomerMemoryProfileDeals => Set<CustomerMemoryProfileDeal>();
    public DbSet<CustomerMemoryProfileEngagementAttribute> CustomerMemoryProfileEngagementAttributes => Set<CustomerMemoryProfileEngagementAttribute>();
    public DbSet<CustomerMemoryProfilePreference> CustomerMemoryProfilePreferences => Set<CustomerMemoryProfilePreference>();
    public DbSet<CustomerMemoryProfilePriceSignal> CustomerMemoryProfilePriceSignals => Set<CustomerMemoryProfilePriceSignal>();
    public DbSet<CustomerMemoryProfileIndustrySignal> CustomerMemoryProfileIndustrySignals => Set<CustomerMemoryProfileIndustrySignal>();
    public DbSet<Company> CompanyOnboardingDrafts => Set<Company>();
    public DbSet<ContextRetrieval> ContextRetrievals => Set<ContextRetrieval>();
    public DbSet<ContextRetrievalSource> ContextRetrievalSources => Set<ContextRetrievalSource>();
    public DbSet<Alert> Alerts => Set<Alert>();
    public DbSet<Escalation> Escalations => Set<Escalation>();
    public DbSet<InsightAcknowledgment> InsightAcknowledgments => Set<InsightAcknowledgment>();
    public DbSet<DashboardDepartmentConfig> DashboardDepartmentConfigs => Set<DashboardDepartmentConfig>();
    public DbSet<DashboardWidgetConfig> DashboardWidgetConfigs => Set<DashboardWidgetConfig>();
    public DbSet<FinanceAccount> FinanceAccounts => Set<FinanceAccount>();
    public DbSet<AccountingConfiguration> AccountingConfigurations => Set<AccountingConfiguration>();
    public DbSet<CompanyCurrencyDefinition> CompanyCurrencyDefinitions => Set<CompanyCurrencyDefinition>();
    public DbSet<ExchangeRateSource> ExchangeRateSources => Set<ExchangeRateSource>();
    public DbSet<ExchangeRateSet> ExchangeRateSets => Set<ExchangeRateSet>();
    public DbSet<ExchangeRateObservation> ExchangeRateObservations => Set<ExchangeRateObservation>();
    public DbSet<ExchangeRateEvidence> ExchangeRateEvidence => Set<ExchangeRateEvidence>();
    public DbSet<ExchangeRateConversion> ExchangeRateConversions => Set<ExchangeRateConversion>();
    public DbSet<ExchangeRateConversionLeg> ExchangeRateConversionLegs => Set<ExchangeRateConversionLeg>();
    public DbSet<ExchangeRateRefreshJob> ExchangeRateRefreshJobs => Set<ExchangeRateRefreshJob>();
    public DbSet<CurrencyRevaluationRun> CurrencyRevaluationRuns => Set<CurrencyRevaluationRun>();
    public DbSet<CurrencyRevaluationPopulationItem> CurrencyRevaluationPopulationItems => Set<CurrencyRevaluationPopulationItem>();
    public DbSet<CurrencyRevaluationRateBinding> CurrencyRevaluationRateBindings => Set<CurrencyRevaluationRateBinding>();
    public DbSet<CurrencyRevaluationProposalLine> CurrencyRevaluationProposalLines => Set<CurrencyRevaluationProposalLine>();
    public DbSet<CurrencyRevaluationReview> CurrencyRevaluationReviews => Set<CurrencyRevaluationReview>();
    public DbSet<CurrencyRevaluationReconciliation> CurrencyRevaluationReconciliations => Set<CurrencyRevaluationReconciliation>();
    public DbSet<CurrencyRevaluationAccountPolicy> CurrencyRevaluationAccountPolicies => Set<CurrencyRevaluationAccountPolicy>();
    public DbSet<CurrencyRevaluationSchedule> CurrencyRevaluationSchedules => Set<CurrencyRevaluationSchedule>();
    public DbSet<AccountingConfigurationAccountRole> AccountingConfigurationAccountRoles => Set<AccountingConfigurationAccountRole>();
    public DbSet<AccountingPolicyPackSelection> AccountingPolicyPackSelections => Set<AccountingPolicyPackSelection>();
    public DbSet<CompanyStatutoryProfile> CompanyStatutoryProfiles => Set<CompanyStatutoryProfile>();
    public DbSet<StatutoryDocumentSeries> StatutoryDocumentSeries => Set<StatutoryDocumentSeries>();
    public DbSet<StatutoryDocumentNumberAllocation> StatutoryDocumentNumberAllocations => Set<StatutoryDocumentNumberAllocation>();
    public DbSet<IssuedStatutoryDocument> IssuedStatutoryDocuments => Set<IssuedStatutoryDocument>();
    public DbSet<CustomerInvoiceElectronicDelivery> CustomerInvoiceElectronicDeliveries => Set<CustomerInvoiceElectronicDelivery>();
    public DbSet<CustomerInvoiceElectronicDeliveryEvent> CustomerInvoiceElectronicDeliveryEvents => Set<CustomerInvoiceElectronicDeliveryEvent>();
    public DbSet<AccountingAuthorityPeriod> AccountingAuthorityPeriods => Set<AccountingAuthorityPeriod>();
    public DbSet<AccountingProviderSwitch> AccountingProviderSwitches => Set<AccountingProviderSwitch>();
    public DbSet<AccountingProviderSwitchAssessment> AccountingProviderSwitchAssessments => Set<AccountingProviderSwitchAssessment>();
    public DbSet<AccountingProviderSwitchCapability> AccountingProviderSwitchCapabilities => Set<AccountingProviderSwitchCapability>();
    public DbSet<AccountingProviderSwitchDataset> AccountingProviderSwitchDatasets => Set<AccountingProviderSwitchDataset>();
    public DbSet<AccountingProviderSwitchGap> AccountingProviderSwitchGaps => Set<AccountingProviderSwitchGap>();
    public DbSet<AccountingProviderSwitchStagedRecord> AccountingProviderSwitchStagedRecords => Set<AccountingProviderSwitchStagedRecord>();
    public DbSet<AccountingProviderSwitchMappingSet> AccountingProviderSwitchMappingSets => Set<AccountingProviderSwitchMappingSet>();
    public DbSet<AccountingProviderSwitchMappingDecision> AccountingProviderSwitchMappingDecisions => Set<AccountingProviderSwitchMappingDecision>();
    public DbSet<AccountingProviderSwitchMappingRecord> AccountingProviderSwitchMappingRecords => Set<AccountingProviderSwitchMappingRecord>();
    public DbSet<AccountingProviderSwitchRehearsal> AccountingProviderSwitchRehearsals => Set<AccountingProviderSwitchRehearsal>();
    public DbSet<AccountingProviderSwitchRehearsalInput> AccountingProviderSwitchRehearsalInputs => Set<AccountingProviderSwitchRehearsalInput>();
    public DbSet<AccountingProviderSwitchRehearsalDatasetResult> AccountingProviderSwitchRehearsalDatasetResults => Set<AccountingProviderSwitchRehearsalDatasetResult>();
    public DbSet<AccountingProviderSwitchReconciliationCheck> AccountingProviderSwitchReconciliationChecks => Set<AccountingProviderSwitchReconciliationCheck>();
    public DbSet<AccountingProviderSwitchManualEvidence> AccountingProviderSwitchManualEvidence => Set<AccountingProviderSwitchManualEvidence>();
    public DbSet<AccountingProviderSwitchCutoverPlan> AccountingProviderSwitchCutoverPlans => Set<AccountingProviderSwitchCutoverPlan>();
    public DbSet<AccountingProviderSwitchPlanApproval> AccountingProviderSwitchPlanApprovals => Set<AccountingProviderSwitchPlanApproval>();
    public DbSet<AccountingProviderSwitchPreparation> AccountingProviderSwitchPreparations => Set<AccountingProviderSwitchPreparation>();
    public DbSet<AccountingProviderSwitchReadinessCheck> AccountingProviderSwitchReadinessChecks => Set<AccountingProviderSwitchReadinessCheck>();
    public DbSet<AccountingProviderSwitchNativeCandidate> AccountingProviderSwitchNativeCandidates => Set<AccountingProviderSwitchNativeCandidate>();
    public DbSet<AccountingProviderSwitchCandidateValidation> AccountingProviderSwitchCandidateValidations => Set<AccountingProviderSwitchCandidateValidation>();
    public DbSet<AccountingProviderSwitchArchiveDependency> AccountingProviderSwitchArchiveDependencies => Set<AccountingProviderSwitchArchiveDependency>();
    public DbSet<AccountingProviderSwitchTargetTransferBatch> AccountingProviderSwitchTargetTransferBatches => Set<AccountingProviderSwitchTargetTransferBatch>();
    public DbSet<AccountingProviderSwitchTargetTransferItem> AccountingProviderSwitchTargetTransferItems => Set<AccountingProviderSwitchTargetTransferItem>();
    public DbSet<AccountingProviderSwitchTargetTransferAttempt> AccountingProviderSwitchTargetTransferAttempts => Set<AccountingProviderSwitchTargetTransferAttempt>();
    public DbSet<AccountingProviderSwitchTargetAcknowledgement> AccountingProviderSwitchTargetAcknowledgements => Set<AccountingProviderSwitchTargetAcknowledgement>();
    public DbSet<AccountingProviderSwitchCutoverExecution> AccountingProviderSwitchCutoverExecutions => Set<AccountingProviderSwitchCutoverExecution>();
    public DbSet<AccountingProviderSwitchFinalSnapshot> AccountingProviderSwitchFinalSnapshots => Set<AccountingProviderSwitchFinalSnapshot>();
    public DbSet<AccountingProviderSwitchFinalCheck> AccountingProviderSwitchFinalChecks => Set<AccountingProviderSwitchFinalCheck>();
    public DbSet<AccountingProviderSwitchActivationApproval> AccountingProviderSwitchActivationApprovals => Set<AccountingProviderSwitchActivationApproval>();
    public DbSet<AccountingProviderSwitchNativeMaterialization> AccountingProviderSwitchNativeMaterializations => Set<AccountingProviderSwitchNativeMaterialization>();
    public DbSet<AccountingProviderSwitchMonitoringRun> AccountingProviderSwitchMonitoringRuns => Set<AccountingProviderSwitchMonitoringRun>();
    public DbSet<AccountingProviderSwitchMonitoringCheck> AccountingProviderSwitchMonitoringChecks => Set<AccountingProviderSwitchMonitoringCheck>();
    public DbSet<AccountingProviderSwitchMonitoringIncident> AccountingProviderSwitchMonitoringIncidents => Set<AccountingProviderSwitchMonitoringIncident>();
    public DbSet<AccountingProviderExport> AccountingProviderExports => Set<AccountingProviderExport>();
    public DbSet<AccountingMigrationRun> AccountingMigrationRuns => Set<AccountingMigrationRun>();
    public DbSet<AccountingMigrationConflict> AccountingMigrationConflicts => Set<AccountingMigrationConflict>();
    public DbSet<AccountingCutoverReport> AccountingCutoverReports => Set<AccountingCutoverReport>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<CompanyBankAccount> CompanyBankAccounts => Set<CompanyBankAccount>();
    public DbSet<BankConnection> BankConnections => Set<BankConnection>();
    public DbSet<BankConsentSession> BankConsentSessions => Set<BankConsentSession>();
    public DbSet<BankConsentVersion> BankConsentVersions => Set<BankConsentVersion>();
    public DbSet<BankConnectionCapabilityGrant> BankConnectionCapabilityGrants => Set<BankConnectionCapabilityGrant>();
    public DbSet<BankDiscoveredAccount> BankDiscoveredAccounts => Set<BankDiscoveredAccount>();
    public DbSet<BankAccountMapping> BankAccountMappings => Set<BankAccountMapping>();
    public DbSet<BankConnectionCredential> BankConnectionCredentials => Set<BankConnectionCredential>();
    public DbSet<BankConnectionAuditEvent> BankConnectionAuditEvents => Set<BankConnectionAuditEvent>();
    public DbSet<BankConsentRevocationTask> BankConsentRevocationTasks => Set<BankConsentRevocationTask>();
    public DbSet<BankFeedCheckpoint> BankFeedCheckpoints => Set<BankFeedCheckpoint>();
    public DbSet<BankFeedRawSourceObject> BankFeedRawSourceObjects => Set<BankFeedRawSourceObject>();
    public DbSet<BankFeedSourceTransaction> BankFeedSourceTransactions => Set<BankFeedSourceTransaction>();
    public DbSet<BankFeedBalanceSnapshot> BankFeedBalanceSnapshots => Set<BankFeedBalanceSnapshot>();
    public DbSet<BankFeedCursorObservation> BankFeedCursorObservations => Set<BankFeedCursorObservation>();
    public DbSet<BankFeedGap> BankFeedGaps => Set<BankFeedGap>();
    public DbSet<Budget> Budgets => Set<Budget>();
    public DbSet<Forecast> Forecasts => Set<Forecast>();
    public DbSet<BankTransaction> BankTransactions => Set<BankTransaction>();
    public DbSet<BankTransactionPaymentLink> BankTransactionPaymentLinks => Set<BankTransactionPaymentLink>();
    public DbSet<BankTransactionPostingStateRecord> BankTransactionPostingStateRecords => Set<BankTransactionPostingStateRecord>();
    public DbSet<BankStatementImport> BankStatementImports => Set<BankStatementImport>();
    public DbSet<BankStatementImportRow> BankStatementImportRows => Set<BankStatementImportRow>();
    public DbSet<BankStatementImportJob> BankStatementImportJobs => Set<BankStatementImportJob>();
    public DbSet<BankStatementImportJobRow> BankStatementImportJobRows => Set<BankStatementImportJobRow>();
    public DbSet<BankStatementImportJobIssue> BankStatementImportJobIssues => Set<BankStatementImportJobIssue>();
    public DbSet<BankStatementCsvMappingProfile> BankStatementCsvMappingProfiles => Set<BankStatementCsvMappingProfile>();
    public DbSet<BankStatementCsvMappingProfileVersion> BankStatementCsvMappingProfileVersions => Set<BankStatementCsvMappingProfileVersion>();
    public DbSet<BankReconciliationFollowUp> BankReconciliationFollowUps => Set<BankReconciliationFollowUp>();
    public DbSet<BankTransactionCashLedgerLink> BankTransactionCashLedgerLinks => Set<BankTransactionCashLedgerLink>();
    public DbSet<ReconciliationSuggestionRecord> ReconciliationSuggestionRecords => Set<ReconciliationSuggestionRecord>();
    public DbSet<PaymentCashLedgerLink> PaymentCashLedgerLinks => Set<PaymentCashLedgerLink>();
    public DbSet<ReconciliationResultRecord> ReconciliationResultRecords => Set<ReconciliationResultRecord>();
    public DbSet<AdvancedReconciliationRule> AdvancedReconciliationRules => Set<AdvancedReconciliationRule>();
    public DbSet<AdvancedReconciliationGroup> AdvancedReconciliationGroups => Set<AdvancedReconciliationGroup>();
    public DbSet<AdvancedReconciliationNode> AdvancedReconciliationNodes => Set<AdvancedReconciliationNode>();
    public DbSet<AdvancedReconciliationEdge> AdvancedReconciliationEdges => Set<AdvancedReconciliationEdge>();
    public DbSet<AdvancedReconciliationReasonContribution> AdvancedReconciliationReasonContributions => Set<AdvancedReconciliationReasonContribution>();
    public DbSet<AdvancedReconciliationResult> AdvancedReconciliationResults => Set<AdvancedReconciliationResult>();
    public DbSet<AdvancedReconciliationEvent> AdvancedReconciliationEvents => Set<AdvancedReconciliationEvent>();
    public DbSet<TreasuryTransfer> TreasuryTransfers => Set<TreasuryTransfer>();
    public DbSet<BankAdjustment> BankAdjustments => Set<BankAdjustment>();
    public DbSet<CardSettlement> CardSettlements => Set<CardSettlement>();
    public DbSet<PayoutSettlement> PayoutSettlements => Set<PayoutSettlement>();
    public DbSet<TreasurySourceEvidence> TreasurySourceEvidence => Set<TreasurySourceEvidence>();
    public DbSet<TreasurySourceEvent> TreasurySourceEvents => Set<TreasurySourceEvent>();
    public DbSet<TreasurySourceLedgerLink> TreasurySourceLedgerLinks => Set<TreasurySourceLedgerLink>();
    public DbSet<PaymentBeneficiaryProfile> PaymentBeneficiaryProfiles => Set<PaymentBeneficiaryProfile>();
    public DbSet<PaymentBatch> PaymentBatches => Set<PaymentBatch>();
    public DbSet<PaymentBatchObligationLink> PaymentBatchObligations => Set<PaymentBatchObligationLink>();
    public DbSet<PaymentBeneficiarySnapshot> PaymentBeneficiarySnapshots => Set<PaymentBeneficiarySnapshot>();
    public DbSet<PaymentInstruction> PaymentInstructions => Set<PaymentInstruction>();
    public DbSet<PaymentBatchValidationResult> PaymentBatchValidationResults => Set<PaymentBatchValidationResult>();
    public DbSet<PaymentBatchValidationIssue> PaymentBatchValidationIssues => Set<PaymentBatchValidationIssue>();
    public DbSet<PaymentBatchExportArtifact> PaymentBatchExportArtifacts => Set<PaymentBatchExportArtifact>();
    public DbSet<PaymentBatchApprovalBinding> PaymentBatchApprovalBindings => Set<PaymentBatchApprovalBinding>();
    public DbSet<PaymentBatchOperation> PaymentBatchOperations => Set<PaymentBatchOperation>();
    public DbSet<PaymentBatchExecution> PaymentBatchExecutions => Set<PaymentBatchExecution>();
    public DbSet<PaymentExecutionAttempt> PaymentExecutionAttempts => Set<PaymentExecutionAttempt>();
    public DbSet<PaymentProviderAcknowledgement> PaymentProviderAcknowledgements => Set<PaymentProviderAcknowledgement>();
    public DbSet<PaymentExecutionInstruction> PaymentExecutionInstructions => Set<PaymentExecutionInstruction>();
    public DbSet<PaymentProviderWebhookReceipt> PaymentProviderWebhookReceipts => Set<PaymentProviderWebhookReceipt>();
    public DbSet<PaymentBatchSettlement> PaymentBatchSettlements => Set<PaymentBatchSettlement>();
    public DbSet<PaymentRemittance> PaymentRemittances => Set<PaymentRemittance>();
    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
    public DbSet<FinanceTransaction> FinanceTransactions => Set<FinanceTransaction>();
    public DbSet<FinanceInvoice> FinanceInvoices => Set<FinanceInvoice>();
    public DbSet<FinanceCounterparty> FinanceCounterparties => Set<FinanceCounterparty>();
    public DbSet<CustomerBillingProfile> CustomerBillingProfiles => Set<CustomerBillingProfile>();
    public DbSet<CustomerBillingProfileVersion> CustomerBillingProfileVersions => Set<CustomerBillingProfileVersion>();
    public DbSet<CustomerBillingSourceConflict> CustomerBillingSourceConflicts => Set<CustomerBillingSourceConflict>();
    public DbSet<CustomerDuplicateCandidate> CustomerDuplicateCandidates => Set<CustomerDuplicateCandidate>();
    public DbSet<CustomerCounterpartyRedirect> CustomerCounterpartyRedirects => Set<CustomerCounterpartyRedirect>();
    public DbSet<CustomerInvoiceCustomerSnapshot> CustomerInvoiceCustomerSnapshots => Set<CustomerInvoiceCustomerSnapshot>();
    public DbSet<CustomerInvoiceDraft> CustomerInvoiceDrafts => Set<CustomerInvoiceDraft>();
    public DbSet<CustomerInvoiceDraftLine> CustomerInvoiceDraftLines => Set<CustomerInvoiceDraftLine>();
    public DbSet<CustomerInvoiceDraftEvidenceLink> CustomerInvoiceDraftEvidenceLinks => Set<CustomerInvoiceDraftEvidenceLink>();
    public DbSet<CustomerInvoiceDraftOperation> CustomerInvoiceDraftOperations => Set<CustomerInvoiceDraftOperation>();
    public DbSet<CustomerInvoiceSchedule> CustomerInvoiceSchedules => Set<CustomerInvoiceSchedule>();
    public DbSet<CustomerInvoiceScheduleLine> CustomerInvoiceScheduleLines => Set<CustomerInvoiceScheduleLine>();
    public DbSet<CustomerInvoiceScheduleEvidenceLink> CustomerInvoiceScheduleEvidenceLinks => Set<CustomerInvoiceScheduleEvidenceLink>();
    public DbSet<CustomerInvoiceScheduleOccurrence> CustomerInvoiceScheduleOccurrences => Set<CustomerInvoiceScheduleOccurrence>();
    public DbSet<CustomerInvoiceScheduleOperation> CustomerInvoiceScheduleOperations => Set<CustomerInvoiceScheduleOperation>();
    public DbSet<CustomerInvoiceRenderedArtifact> CustomerInvoiceRenderedArtifacts => Set<CustomerInvoiceRenderedArtifact>();
    public DbSet<CustomerInvoiceEmailDelivery> CustomerInvoiceEmailDeliveries => Set<CustomerInvoiceEmailDelivery>();
    public DbSet<CustomerInvoiceCorrection> CustomerInvoiceCorrections => Set<CustomerInvoiceCorrection>();
    public DbSet<CustomerInvoiceRefundExecution> CustomerInvoiceRefundExecutions => Set<CustomerInvoiceRefundExecution>();
    public DbSet<CustomerInvoiceCorrectionAllocationAdjustment> CustomerInvoiceCorrectionAllocationAdjustments => Set<CustomerInvoiceCorrectionAllocationAdjustment>();
    public DbSet<CustomerCollectionPolicy> CustomerCollectionPolicies => Set<CustomerCollectionPolicy>();
    public DbSet<CustomerCollectionPolicyStage> CustomerCollectionPolicyStages => Set<CustomerCollectionPolicyStage>();
    public DbSet<CustomerCollectionPolicyException> CustomerCollectionPolicyExceptions => Set<CustomerCollectionPolicyException>();
    public DbSet<CustomerStatementSnapshot> CustomerStatementSnapshots => Set<CustomerStatementSnapshot>();
    public DbSet<CustomerStatementItem> CustomerStatementItems => Set<CustomerStatementItem>();
    public DbSet<CustomerCollectionCase> CustomerCollectionCases => Set<CustomerCollectionCase>();
    public DbSet<CustomerCollectionAction> CustomerCollectionActions => Set<CustomerCollectionAction>();
    public DbSet<CustomerReminderDraft> CustomerReminderDrafts => Set<CustomerReminderDraft>();
    public DbSet<CustomerReminderDelivery> CustomerReminderDeliveries => Set<CustomerReminderDelivery>();
    public DbSet<CustomerCollectionWorkerLease> CustomerCollectionWorkerLeases => Set<CustomerCollectionWorkerLease>();
    public DbSet<FinanceBill> FinanceBills => Set<FinanceBill>();
    public DbSet<SupplierSubscription> SupplierSubscriptions => Set<SupplierSubscription>();
    public DbSet<SupplierSubscriptionBillMatch> SupplierSubscriptionBillMatches => Set<SupplierSubscriptionBillMatch>();
    public DbSet<SupplierSubscriptionIntakeProposal> SupplierSubscriptionIntakeProposals => Set<SupplierSubscriptionIntakeProposal>();
    public DbSet<FinanceAsset> FinanceAssets => Set<FinanceAsset>();
    public DbSet<FixedAssetClass> FixedAssetClasses => Set<FixedAssetClass>();
    public DbSet<FixedAssetRegisterItem> FixedAssetRegisterItems => Set<FixedAssetRegisterItem>();
    public DbSet<FixedAssetComponent> FixedAssetComponents => Set<FixedAssetComponent>();
    public DbSet<FixedAssetBookEvent> FixedAssetBookEvents => Set<FixedAssetBookEvent>();
    public DbSet<FixedAssetMigrationConflict> FixedAssetMigrationConflicts => Set<FixedAssetMigrationConflict>();
    public DbSet<FixedAssetDepreciationRun> FixedAssetDepreciationRuns => Set<FixedAssetDepreciationRun>();
    public DbSet<FixedAssetDepreciationRunItem> FixedAssetDepreciationRunItems => Set<FixedAssetDepreciationRunItem>();
    public DbSet<FinanceBalance> FinanceBalances => Set<FinanceBalance>();
    public DbSet<FinancePolicyConfiguration> FinancePolicyConfigurations => Set<FinancePolicyConfiguration>();
    public DbSet<FinanceSeedAnomaly> FinanceSeedAnomalies => Set<FinanceSeedAnomaly>();
    public DbSet<FinanceSimulationStepLog> FinanceSimulationStepLogs => Set<FinanceSimulationStepLog>();
    public DbSet<FinanceWorkflowTriggerExecution> FinanceWorkflowTriggerExecutions => Set<FinanceWorkflowTriggerExecution>();
    public DbSet<FinanceWorkflowTriggerCheckExecution> FinanceWorkflowTriggerCheckExecutions => Set<FinanceWorkflowTriggerCheckExecution>();
    public DbSet<FinanceSeedBackfillRun> FinanceSeedBackfillRuns => Set<FinanceSeedBackfillRun>();
    public DbSet<FinanceSeedBackfillAttempt> FinanceSeedBackfillAttempts => Set<FinanceSeedBackfillAttempt>();
    public DbSet<FinanceAgentInsight> FinanceAgentInsights => Set<FinanceAgentInsight>();
    public DbSet<FiscalPeriod> FiscalPeriods => Set<FiscalPeriod>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<LedgerEntrySourceMapping> LedgerEntrySourceMappings => Set<LedgerEntrySourceMapping>();
    public DbSet<LedgerEntryLine> LedgerEntryLines => Set<LedgerEntryLine>();
    public DbSet<LedgerEntryLineDimension> LedgerEntryLineDimensions => Set<LedgerEntryLineDimension>();
    public DbSet<AccountingDimensionType> AccountingDimensionTypes => Set<AccountingDimensionType>();
    public DbSet<AccountingDimensionMember> AccountingDimensionMembers => Set<AccountingDimensionMember>();
    public DbSet<AccountingDimensionAccountPolicy> AccountingDimensionAccountPolicies => Set<AccountingDimensionAccountPolicy>();
    public DbSet<AccountingDimensionCombinationRule> AccountingDimensionCombinationRules => Set<AccountingDimensionCombinationRule>();
    public DbSet<AccountingDimensionExternalMapping> AccountingDimensionExternalMappings => Set<AccountingDimensionExternalMapping>();
    public DbSet<AccountingDimensionMappingConflict> AccountingDimensionMappingConflicts => Set<AccountingDimensionMappingConflict>();
    public DbSet<AccountingAllocationTemplate> AccountingAllocationTemplates => Set<AccountingAllocationTemplate>();
    public DbSet<AccountingAllocationTemplateVersion> AccountingAllocationTemplateVersions => Set<AccountingAllocationTemplateVersion>();
    public DbSet<AccountingAllocationTemplateLine> AccountingAllocationTemplateLines => Set<AccountingAllocationTemplateLine>();
    public DbSet<AccountingAllocationApplication> AccountingAllocationApplications => Set<AccountingAllocationApplication>();
    public DbSet<AccountingAllocationApplicationLine> AccountingAllocationApplicationLines => Set<AccountingAllocationApplicationLine>();
    public DbSet<AccountingAllocationEvidenceLink> AccountingAllocationEvidenceLinks => Set<AccountingAllocationEvidenceLink>();
    public DbSet<AccountingSchedule> AccountingSchedules => Set<AccountingSchedule>();
    public DbSet<AccountingScheduleVersion> AccountingScheduleVersions => Set<AccountingScheduleVersion>();
    public DbSet<AccountingScheduleLine> AccountingScheduleLines => Set<AccountingScheduleLine>();
    public DbSet<AccountingScheduleLineDimension> AccountingScheduleLineDimensions => Set<AccountingScheduleLineDimension>();
    public DbSet<AccountingScheduleEvidenceLink> AccountingScheduleEvidenceLinks => Set<AccountingScheduleEvidenceLink>();
    public DbSet<AccountingScheduleApprovalBinding> AccountingScheduleApprovalBindings => Set<AccountingScheduleApprovalBinding>();
    public DbSet<AccountingScheduleOccurrence> AccountingScheduleOccurrences => Set<AccountingScheduleOccurrence>();
    public DbSet<AccountingScheduleOccurrenceException> AccountingScheduleExceptions => Set<AccountingScheduleOccurrenceException>();
    public DbSet<AccountingScheduleOperation> AccountingScheduleOperations => Set<AccountingScheduleOperation>();
    public DbSet<AccountingCloseTemplate> AccountingCloseTemplates => Set<AccountingCloseTemplate>();
    public DbSet<AccountingCloseTemplateVersion> AccountingCloseTemplateVersions => Set<AccountingCloseTemplateVersion>();
    public DbSet<AccountingCloseTemplateSection> AccountingCloseTemplateSections => Set<AccountingCloseTemplateSection>();
    public DbSet<AccountingCloseTaskDefinition> AccountingCloseTaskDefinitions => Set<AccountingCloseTaskDefinition>();
    public DbSet<AccountingCloseTaskDefinitionDependency> AccountingCloseTaskDefinitionDependencies => Set<AccountingCloseTaskDefinitionDependency>();
    public DbSet<AccountingCloseEvidenceRequirement> AccountingCloseEvidenceRequirements => Set<AccountingCloseEvidenceRequirement>();
    public DbSet<AccountingCloseTemplateHistory> AccountingCloseTemplateHistory => Set<AccountingCloseTemplateHistory>();
    public DbSet<AccountingCloseInstance> AccountingCloseInstances => Set<AccountingCloseInstance>();
    public DbSet<AccountingCloseTask> AccountingCloseTasks => Set<AccountingCloseTask>();
    public DbSet<AccountingCloseTaskDependency> AccountingCloseTaskDependencies => Set<AccountingCloseTaskDependency>();
    public DbSet<AccountingCloseTaskEvidence> AccountingCloseTaskEvidence => Set<AccountingCloseTaskEvidence>();
    public DbSet<AccountingCloseTaskNote> AccountingCloseTaskNotes => Set<AccountingCloseTaskNote>();
    public DbSet<AccountingCloseTaskBlocker> AccountingCloseTaskBlockers => Set<AccountingCloseTaskBlocker>();
    public DbSet<AccountingCloseStatusHistory> AccountingCloseStatusHistory => Set<AccountingCloseStatusHistory>();
    public DbSet<AccountingCloseOperation> AccountingCloseOperations => Set<AccountingCloseOperation>();
    public DbSet<CompanyAccountingClosePolicy> CompanyAccountingClosePolicies => Set<CompanyAccountingClosePolicy>();
    public DbSet<AccountingCloseReadinessSnapshot> AccountingCloseReadinessSnapshots => Set<AccountingCloseReadinessSnapshot>();
    public DbSet<AccountingCloseReadinessCheck> AccountingCloseReadinessChecks => Set<AccountingCloseReadinessCheck>();
    public DbSet<AccountingCloseWaiver> AccountingCloseWaivers => Set<AccountingCloseWaiver>();
    public DbSet<AccountingCloseReopenRequest> AccountingCloseReopenRequests => Set<AccountingCloseReopenRequest>();
    public DbSet<AccountingCloseSignOff> AccountingCloseSignOffs => Set<AccountingCloseSignOff>();
    public DbSet<VoucherSeries> VoucherSeries => Set<VoucherSeries>();
    public DbSet<VoucherSequence> VoucherSequences => Set<VoucherSequence>();
    public DbSet<AccountingAccountLifecycleHistory> AccountingAccountLifecycleHistory => Set<AccountingAccountLifecycleHistory>();
    public DbSet<AccountingSeriesPolicy> AccountingSeriesPolicies => Set<AccountingSeriesPolicy>();
    public DbSet<AccountingVoucherGapEvidence> AccountingVoucherGapEvidence => Set<AccountingVoucherGapEvidence>();
    public DbSet<AccountingCommerceEventReceipt> AccountingCommerceEventReceipts => Set<AccountingCommerceEventReceipt>();
    public DbSet<LedgerPostingIdentity> LedgerPostingIdentities => Set<LedgerPostingIdentity>();
    public DbSet<ManualJournalDraft> ManualJournalDrafts => Set<ManualJournalDraft>();
    public DbSet<ManualJournalDraftLine> ManualJournalDraftLines => Set<ManualJournalDraftLine>();
    public DbSet<ManualJournalDraftLineDimension> ManualJournalDraftLineDimensions => Set<ManualJournalDraftLineDimension>();
    public DbSet<ManualJournalEvidenceLink> ManualJournalEvidenceLinks => Set<ManualJournalEvidenceLink>();
    public DbSet<ManualJournalOperation> ManualJournalOperations => Set<ManualJournalOperation>();
    public DbSet<LedgerEntryEvidenceLink> LedgerEntryEvidenceLinks => Set<LedgerEntryEvidenceLink>();
    public DbSet<CustomerInvoiceAccountingProfile> CustomerInvoiceAccountingProfiles => Set<CustomerInvoiceAccountingProfile>();
    public DbSet<CustomerInvoiceAccountingLine> CustomerInvoiceAccountingLines => Set<CustomerInvoiceAccountingLine>();
    public DbSet<SupplierBillAccountingProfile> SupplierBillAccountingProfiles => Set<SupplierBillAccountingProfile>();
    public DbSet<SupplierBillAccountingLine> SupplierBillAccountingLines => Set<SupplierBillAccountingLine>();
    public DbSet<TrialBalanceSnapshot> TrialBalanceSnapshots => Set<TrialBalanceSnapshot>();
    public DbSet<FinancialStatementSnapshot> FinancialStatementSnapshots => Set<FinancialStatementSnapshot>();
    public DbSet<FinancialStatementSnapshotLine> FinancialStatementSnapshotLines => Set<FinancialStatementSnapshotLine>();
    public DbSet<FinancialReportSuiteSnapshot> FinancialReportSuiteSnapshots => Set<FinancialReportSuiteSnapshot>();
    public DbSet<ReportDefinition> ReportDefinitions => Set<ReportDefinition>();
    public DbSet<ReportDefinitionVersion> ReportDefinitionVersions => Set<ReportDefinitionVersion>();
    public DbSet<ReportDefinitionSection> ReportDefinitionSections => Set<ReportDefinitionSection>();
    public DbSet<ReportDefinitionLine> ReportDefinitionLines => Set<ReportDefinitionLine>();
    public DbSet<ReportDefinitionAccountGroup> ReportDefinitionAccountGroups => Set<ReportDefinitionAccountGroup>();
    public DbSet<ReportDefinitionAccountGroupMember> ReportDefinitionAccountGroupMembers => Set<ReportDefinitionAccountGroupMember>();
    public DbSet<ReportDefinitionComparison> ReportDefinitionComparisons => Set<ReportDefinitionComparison>();
    public DbSet<ReportDefinitionValidationResult> ReportDefinitionValidationResults => Set<ReportDefinitionValidationResult>();
    public DbSet<ReportDefinitionValidationIssue> ReportDefinitionValidationIssues => Set<ReportDefinitionValidationIssue>();
    public DbSet<ReportDefinitionApproval> ReportDefinitionApprovals => Set<ReportDefinitionApproval>();
    public DbSet<ReportDefinitionCommandReceipt> ReportDefinitionCommandReceipts => Set<ReportDefinitionCommandReceipt>();
    public DbSet<AccountingTaxReview> AccountingTaxReviews => Set<AccountingTaxReview>();
    public DbSet<VatFilingPeriod> VatFilingPeriods => Set<VatFilingPeriod>();
    public DbSet<VatReturn> VatReturns => Set<VatReturn>();
    public DbSet<HmrcSandboxConnection> HmrcSandboxConnections => Set<HmrcSandboxConnection>();
    public DbSet<HmrcSandboxSubmission> HmrcSandboxSubmissions => Set<HmrcSandboxSubmission>();
    public DbSet<VatReturnBoxResult> VatReturnBoxResults => Set<VatReturnBoxResult>();
    public DbSet<VatReturnSourceContribution> VatReturnSourceContributions => Set<VatReturnSourceContribution>();
    public DbSet<VatReturnValidationIssue> VatReturnValidationIssues => Set<VatReturnValidationIssue>();
    public DbSet<VatReturnReview> VatReturnReviews => Set<VatReturnReview>();
    public DbSet<ComplianceObligationInstance> ComplianceObligationInstances => Set<ComplianceObligationInstance>();
    public DbSet<ComplianceObligationDefinition> ComplianceObligationDefinitions => Set<ComplianceObligationDefinition>();
    public DbSet<ComplianceObligationHistory> ComplianceObligationHistory => Set<ComplianceObligationHistory>();
    public DbSet<AuditPackage> AuditPackages => Set<AuditPackage>();
    public DbSet<AccountantCompanyGrant> AccountantCompanyGrants => Set<AccountantCompanyGrant>();
    public DbSet<AccountantReviewEngagement> AccountantReviewEngagements => Set<AccountantReviewEngagement>();
    public DbSet<AccountantReviewItem> AccountantReviewItems => Set<AccountantReviewItem>();
    public DbSet<AccountantEvidenceRequest> AccountantEvidenceRequests => Set<AccountantEvidenceRequest>();
    public DbSet<AccountantEvidenceResponse> AccountantEvidenceResponses => Set<AccountantEvidenceResponse>();
    public DbSet<AccountantEngagementSignOff> AccountantEngagementSignOffs => Set<AccountantEngagementSignOff>();
    public DbSet<AccountantReviewHistory> AccountantReviewHistory => Set<AccountantReviewHistory>();
    public DbSet<YearEndRun> YearEndRuns => Set<YearEndRun>();
    public DbSet<YearEndReadinessSnapshot> YearEndReadinessSnapshots => Set<YearEndReadinessSnapshot>();
    public DbSet<YearEndRetainedEarningsProposal> YearEndRetainedEarningsProposals => Set<YearEndRetainedEarningsProposal>();
    public DbSet<YearEndOpeningBalanceCandidate> YearEndOpeningBalanceCandidates => Set<YearEndOpeningBalanceCandidate>();
    public DbSet<YearEndApprovalSignOff> YearEndApprovalSignOffs => Set<YearEndApprovalSignOff>();
    public DbSet<YearEndSubsequentEvent> YearEndSubsequentEvents => Set<YearEndSubsequentEvent>();
    public DbSet<YearEndCorrectionRecord> YearEndCorrectionRecords => Set<YearEndCorrectionRecord>();
    public DbSet<YearEndHistory> YearEndHistory => Set<YearEndHistory>();
    public DbSet<YearEndOperation> YearEndOperations => Set<YearEndOperation>();
    public DbSet<AuditPackageApproval> AuditPackageApprovals => Set<AuditPackageApproval>();
    public DbSet<AuditPackageArtifact> AuditPackageArtifacts => Set<AuditPackageArtifact>();
    public DbSet<AuditPackageGenerationAttempt> AuditPackageGenerationAttempts => Set<AuditPackageGenerationAttempt>();
    public DbSet<AuditPackageDownloadAuthorization> AuditPackageDownloadAuthorizations => Set<AuditPackageDownloadAuthorization>();
    public DbSet<AuditPackageVerificationResult> AuditPackageVerificationResults => Set<AuditPackageVerificationResult>();
    public DbSet<ComplianceSubmissionEvidence> ComplianceSubmissionEvidence => Set<ComplianceSubmissionEvidence>();
    public DbSet<ComplianceAuthorityAcknowledgement> ComplianceAuthorityAcknowledgements => Set<ComplianceAuthorityAcknowledgement>();
    public DbSet<ComplianceReminder> ComplianceReminders => Set<ComplianceReminder>();
    public DbSet<ComplianceCommandReceipt> ComplianceCommandReceipts => Set<ComplianceCommandReceipt>();
    public DbSet<AccountingPeriodHistory> AccountingPeriodHistory => Set<AccountingPeriodHistory>();
    public DbSet<AccountingExportJob> AccountingExportJobs => Set<AccountingExportJob>();
    public DbSet<FinancialStatementMapping> FinancialStatementMappings => Set<FinancialStatementMapping>();
    public DbSet<CompanySimulationState> CompanySimulationStates => Set<CompanySimulationState>();
    public DbSet<CompanySimulationRunHistory> CompanySimulationRunHistories => Set<CompanySimulationRunHistory>();
    public DbSet<MailboxConnection> MailboxConnections => Set<MailboxConnection>();
    public DbSet<AgentEmailDraft> AgentEmailDrafts => Set<AgentEmailDraft>();
    public DbSet<ExternalAccountConnection> ExternalAccountConnections => Set<ExternalAccountConnection>();
    public DbSet<CalendarConnection> CalendarConnections => Set<CalendarConnection>();
    public DbSet<MailboxFolderSyncCursor> MailboxFolderSyncCursors => Set<MailboxFolderSyncCursor>();
    public DbSet<MailboxOAuthAuthorizationState> MailboxOAuthAuthorizationStates => Set<MailboxOAuthAuthorizationState>();
    public DbSet<FortnoxConnection> FortnoxConnections => Set<FortnoxConnection>();
    public DbSet<FortnoxOAuthState> FortnoxOAuthStates => Set<FortnoxOAuthState>();
    public DbSet<FortnoxSyncHistory> FortnoxSyncHistories => Set<FortnoxSyncHistory>();
    public DbSet<FortnoxExternalReference> FortnoxExternalReferences => Set<FortnoxExternalReference>();
    public DbSet<EmailIngestionRun> EmailIngestionRuns => Set<EmailIngestionRun>();
    public DbSet<EmailMessageSnapshot> EmailMessageSnapshots => Set<EmailMessageSnapshot>();
    public DbSet<EmailAttachmentSnapshot> EmailAttachmentSnapshots => Set<EmailAttachmentSnapshot>();
    public DbSet<BillDuplicateCheck> BillDuplicateChecks => Set<BillDuplicateCheck>();
    public DbSet<NormalizedBillExtraction> NormalizedBillExtractions => Set<NormalizedBillExtraction>();
    public DbSet<DetectedBill> DetectedBills => Set<DetectedBill>();
    public DbSet<DetectedBillField> DetectedBillFields => Set<DetectedBillField>();
    public DbSet<FinanceBillReviewState> FinanceBillReviewStates => Set<FinanceBillReviewState>();
    public DbSet<FinanceBillReviewAction> FinanceBillReviewActions => Set<FinanceBillReviewAction>();
    public DbSet<BillApprovalProposal> BillApprovalProposals => Set<BillApprovalProposal>();
    public DbSet<SupplierInvoicePaymentProposal> SupplierInvoicePaymentProposals => Set<SupplierInvoicePaymentProposal>();
    public DbSet<SupplierInvoiceSourceDocumentAttachment> SupplierInvoiceSourceDocumentAttachments => Set<SupplierInvoiceSourceDocumentAttachment>();
    public DbSet<SupplierInvoiceDraftAction> SupplierInvoiceDraftActions => Set<SupplierInvoiceDraftAction>();
    public DbSet<SupplierInvoiceCorrectionAction> SupplierInvoiceCorrectionActions => Set<SupplierInvoiceCorrectionAction>();
    public DbSet<SupplierInvoiceEnrichmentAction> SupplierInvoiceEnrichmentActions => Set<SupplierInvoiceEnrichmentAction>();
    public DbSet<CompanySimulationRunTransition> CompanySimulationRunTransitions => Set<CompanySimulationRunTransition>();
    public DbSet<CompanySimulationRunDayLog> CompanySimulationRunDayLogs => Set<CompanySimulationRunDayLog>();
    public DbSet<SimulationCashDeltaRecord> SimulationCashDeltaRecords => Set<SimulationCashDeltaRecord>();
    public DbSet<SimulationEventRecord> SimulationEventRecords => Set<SimulationEventRecord>();
    public DbSet<FinanceIntegrationConnection> FinanceIntegrationConnections => Set<FinanceIntegrationConnection>();
    public DbSet<FinanceIntegrationToken> FinanceIntegrationTokens => Set<FinanceIntegrationToken>();
    public DbSet<FinanceIntegrationSyncState> FinanceIntegrationSyncStates => Set<FinanceIntegrationSyncState>();
    public DbSet<FinanceExternalReference> FinanceExternalReferences => Set<FinanceExternalReference>();
    public DbSet<FinanceIntegrationAuditEvent> FinanceIntegrationAuditEvents => Set<FinanceIntegrationAuditEvent>();
    public DbSet<FinanceIntegrationWriteCommandRecord> FinanceIntegrationWriteCommands => Set<FinanceIntegrationWriteCommandRecord>();
    public DbSet<FinanceIntegrationProviderConfiguration> FinanceIntegrationProviderConfigurations => Set<FinanceIntegrationProviderConfiguration>();
    public DbSet<FinanceIntegrationProviderConfigurationAudit> FinanceIntegrationProviderConfigurationAudits => Set<FinanceIntegrationProviderConfigurationAudit>();
    public DbSet<SupplierApprovalAutomationRule> SupplierApprovalAutomationRules => Set<SupplierApprovalAutomationRule>();
    public DbSet<Lead> Leads => Set<Lead>();
    public DbSet<Deal> Deals => Set<Deal>();
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<CustomerCompany> CustomerCompanies => Set<CustomerCompany>();
    public DbSet<SalesActivity> SalesActivities => Set<SalesActivity>();
    public DbSet<SalesPipelineStage> SalesPipelineStages => Set<SalesPipelineStage>();
    public DbSet<SalesAgentRecommendation> SalesAgentRecommendations => Set<SalesAgentRecommendation>();
    public DbSet<SalesMeetingInvitation> SalesMeetingInvitations => Set<SalesMeetingInvitation>();
    public DbSet<SalesMeetingChangeRequest> SalesMeetingChangeRequests => Set<SalesMeetingChangeRequest>();
    public DbSet<SalesBrowserRoom> SalesBrowserRooms => Set<SalesBrowserRoom>();
    public DbSet<SalesRoomInvitationGrant> SalesRoomInvitationGrants => Set<SalesRoomInvitationGrant>();
    public DbSet<SalesRoomParticipant> SalesRoomParticipants => Set<SalesRoomParticipant>();
    public DbSet<SalesRoomConsent> SalesRoomConsents => Set<SalesRoomConsent>();
    public DbSet<SalesRoomOperation> SalesRoomOperations => Set<SalesRoomOperation>();
    public DbSet<SalesRoomProviderEvent> SalesRoomProviderEvents => Set<SalesRoomProviderEvent>();
    public DbSet<SalesRoomPresentationAudience> SalesRoomPresentationAudience => Set<SalesRoomPresentationAudience>();
    public DbSet<SalesRoomAgentSpeech> SalesRoomAgentSpeech => Set<SalesRoomAgentSpeech>();
    public DbSet<SalesRoomAgentTranscript> SalesRoomAgentTranscripts => Set<SalesRoomAgentTranscript>();
    public DbSet<SalesRoomFloor> SalesRoomFloors => Set<SalesRoomFloor>();
    public DbSet<SalesRoomPlaybackStopAcknowledgement> SalesRoomPlaybackStopAcknowledgements => Set<SalesRoomPlaybackStopAcknowledgement>();
    public DbSet<SalesMeetingSession> SalesMeetingSessions => Set<SalesMeetingSession>();
    public DbSet<SalesNarrationRevision> SalesNarrationRevisions => Set<SalesNarrationRevision>();
    public DbSet<SalesNarrationAsset> SalesNarrationAssets => Set<SalesNarrationAsset>();
    public DbSet<SalesNarrationSegment> SalesNarrationSegments => Set<SalesNarrationSegment>();
    public DbSet<SalesNarrationAttempt> SalesNarrationAttempts => Set<SalesNarrationAttempt>();
    public DbSet<SalesPresentationDeck> SalesPresentationDecks => Set<SalesPresentationDeck>();
    public DbSet<SalesPresentationSlide> SalesPresentationSlides => Set<SalesPresentationSlide>();
    public DbSet<SalesPresentationPreset> SalesPresentationPresets => Set<SalesPresentationPreset>();
    public DbSet<SalesPresentationPresetVersion> SalesPresentationPresetVersions => Set<SalesPresentationPresetVersion>();
    public DbSet<SalesPresentationPresetAsset> SalesPresentationPresetAssets => Set<SalesPresentationPresetAsset>();
    public DbSet<SalesPresentationPresetSlide> SalesPresentationPresetSlides => Set<SalesPresentationPresetSlide>();
    public DbSet<SalesPresentationRun> SalesPresentationRuns => Set<SalesPresentationRun>();
    public DbSet<SalesPresentationRunArtifact> SalesPresentationRunArtifacts => Set<SalesPresentationRunArtifact>();
    public DbSet<SalesPresentationLegacyCompatibilityRecord> SalesPresentationLegacyCompatibilityRecords => Set<SalesPresentationLegacyCompatibilityRecord>();
    public DbSet<SalesCampaignPresentationActivity> SalesCampaignPresentationActivities => Set<SalesCampaignPresentationActivity>();
    public DbSet<SalesCampaignPresentationRun> SalesCampaignPresentationRuns => Set<SalesCampaignPresentationRun>();
    public DbSet<SalesMeetingArtifact> SalesMeetingArtifacts => Set<SalesMeetingArtifact>();
    public DbSet<SalesMeetingTranscriptSegment> SalesMeetingTranscriptSegments => Set<SalesMeetingTranscriptSegment>();
    public DbSet<SalesMeetingQuestion> SalesMeetingQuestions => Set<SalesMeetingQuestion>();
    public DbSet<SalesMeetingQuestionEvidence> SalesMeetingQuestionEvidence => Set<SalesMeetingQuestionEvidence>();
    public DbSet<SalesMeetingObservation> SalesMeetingObservations => Set<SalesMeetingObservation>();
    public DbSet<SalesMeetingActionItem> SalesMeetingActionItems => Set<SalesMeetingActionItem>();
    public DbSet<SalesMeetingMinutes> SalesMeetingMinutes => Set<SalesMeetingMinutes>();
    public DbSet<SalesMeetingMinutesItem> SalesMeetingMinutesItems => Set<SalesMeetingMinutesItem>();
    public DbSet<SalesMeetingInternalIntelligence> SalesMeetingInternalIntelligence => Set<SalesMeetingInternalIntelligence>();
    public DbSet<SalesMeetingInternalIntelligenceItem> SalesMeetingInternalIntelligenceItems => Set<SalesMeetingInternalIntelligenceItem>();
    public DbSet<SalesMeetingChangeProposal> SalesMeetingChangeProposals => Set<SalesMeetingChangeProposal>();
    public DbSet<SalesMeetingVoiceSession> SalesMeetingVoiceSessions => Set<SalesMeetingVoiceSession>();
    public DbSet<SalesMeetingVoiceEventReceipt> SalesMeetingVoiceEventReceipts => Set<SalesMeetingVoiceEventReceipt>();
    public DbSet<SalesMeetingTranscriptSubscription> SalesMeetingTranscriptSubscriptions => Set<SalesMeetingTranscriptSubscription>();
    public DbSet<SalesMeetingTranscriptIngestion> SalesMeetingTranscriptIngestions => Set<SalesMeetingTranscriptIngestion>();
    public DbSet<SalesMeetingProviderTranscript> SalesMeetingProviderTranscripts => Set<SalesMeetingProviderTranscript>();
    public DbSet<SalesMeetingTranscriptProvenance> SalesMeetingTranscriptProvenance => Set<SalesMeetingTranscriptProvenance>();
    public DbSet<TeamsTenantRegistration> TeamsTenantRegistrations => Set<TeamsTenantRegistration>();
    public DbSet<TeamsAdminConsentSession> TeamsAdminConsentSessions => Set<TeamsAdminConsentSession>();
    public DbSet<TeamsMeetingCall> TeamsMeetingCalls => Set<TeamsMeetingCall>();
    public DbSet<TeamsCallNotificationReceipt> TeamsCallNotificationReceipts => Set<TeamsCallNotificationReceipt>();
    public DbSet<SalesActionApproval> SalesActionApprovals => Set<SalesActionApproval>();
    public DbSet<SalesEmailLink> SalesEmailLinks => Set<SalesEmailLink>();
    public DbSet<SalesSequence> SalesSequences => Set<SalesSequence>();
    public DbSet<SalesSequenceStep> SalesSequenceSteps => Set<SalesSequenceStep>();
    public DbSet<SalesCampaign> SalesCampaigns => Set<SalesCampaign>();
    public DbSet<SalesCampaignContact> SalesCampaignContacts => Set<SalesCampaignContact>();
    public DbSet<SalesCampaignObjective> SalesCampaignObjectives => Set<SalesCampaignObjective>();
    public DbSet<SalesCampaignOffer> SalesCampaignOffers => Set<SalesCampaignOffer>();
    public DbSet<SalesCampaignAudienceSegment> SalesCampaignAudienceSegments => Set<SalesCampaignAudienceSegment>();
    public DbSet<SalesCampaignAudienceSnapshot> SalesCampaignAudienceSnapshots => Set<SalesCampaignAudienceSnapshot>();
    public DbSet<SalesCampaignAudienceMember> SalesCampaignAudienceMembers => Set<SalesCampaignAudienceMember>();
    public DbSet<SalesCampaignMilestone> SalesCampaignMilestones => Set<SalesCampaignMilestone>();
    public DbSet<SalesCampaignActivity> SalesCampaignActivities => Set<SalesCampaignActivity>();
    public DbSet<SalesCampaignKpiDefinition> SalesCampaignKpiDefinitions => Set<SalesCampaignKpiDefinition>();
    public DbSet<SalesCampaignKpiSnapshot> SalesCampaignKpiSnapshots => Set<SalesCampaignKpiSnapshot>();
    public DbSet<SalesCampaignCost> SalesCampaignCosts => Set<SalesCampaignCost>();
    public DbSet<SalesSequenceExecution> SalesSequenceExecutions => Set<SalesSequenceExecution>();
    public DbSet<SalesSequenceExecutionStep> SalesSequenceExecutionSteps => Set<SalesSequenceExecutionStep>();
    public DbSet<SalesAutomationPolicy> SalesAutomationPolicies => Set<SalesAutomationPolicy>();
    public DbSet<OutboundMessageReview> OutboundMessageReviews => Set<OutboundMessageReview>();
    public DbSet<WebsiteLeadSubmission> WebsiteLeadSubmissions => Set<WebsiteLeadSubmission>();
    public DbSet<SalesMessagePerformance> SalesMessagePerformances => Set<SalesMessagePerformance>();
    public DbSet<SalesFinanceHandoff> SalesFinanceHandoffs => Set<SalesFinanceHandoff>();
    public DbSet<RevenueForecastSnapshot> RevenueForecastSnapshots => Set<RevenueForecastSnapshot>();
    public DbSet<DealRiskScoreSnapshot> DealRiskScoreSnapshots => Set<DealRiskScoreSnapshot>();
    public DbSet<DealIntelligenceSignal> DealIntelligenceSignals => Set<DealIntelligenceSignal>();
    public DbSet<IdealCustomerProfile> IdealCustomerProfiles => Set<IdealCustomerProfile>();
    public DbSet<ProspectSourcePolicy> ProspectSourcePolicies => Set<ProspectSourcePolicy>();
    public DbSet<ProspectingRun> ProspectingRuns => Set<ProspectingRun>();
    public DbSet<ProspectAccount> ProspectAccounts => Set<ProspectAccount>();
    public DbSet<ProspectContact> ProspectContacts => Set<ProspectContact>();
    public DbSet<ProspectSignal> ProspectSignals => Set<ProspectSignal>();
    public DbSet<SalesSuppression> SalesSuppressions => Set<SalesSuppression>();
    public DbSet<SalesAcquisitionCampaign> SalesAcquisitionCampaigns => Set<SalesAcquisitionCampaign>();
    public DbSet<SalesSourceTouch> SalesSourceTouches => Set<SalesSourceTouch>();
    public DbSet<SalesSourceAttribution> SalesSourceAttributions => Set<SalesSourceAttribution>();
    public DbSet<SalesContactPermission> SalesContactPermissions => Set<SalesContactPermission>();
    public DbSet<MarketingObjective> MarketingObjectives => Set<MarketingObjective>();
    public DbSet<MarketingPlan> MarketingPlans => Set<MarketingPlan>();
    public DbSet<MarketingPlanObjective> MarketingPlanObjectives => Set<MarketingPlanObjective>();
    public DbSet<MarketingPlanSegment> MarketingPlanSegments => Set<MarketingPlanSegment>();
    public DbSet<MarketingPlanCampaign> MarketingPlanCampaigns => Set<MarketingPlanCampaign>();
    public DbSet<MarketingPlanCampaignSegment> MarketingPlanCampaignSegments => Set<MarketingPlanCampaignSegment>();
    public DbSet<MarketingContentBrief> MarketingContentBriefs => Set<MarketingContentBrief>();
    public DbSet<MarketingContentVariant> MarketingContentVariants => Set<MarketingContentVariant>();
    public DbSet<MarketingSalesHandoff> MarketingSalesHandoffs => Set<MarketingSalesHandoff>();
    public DbSet<MarketingChannelObservation> MarketingChannelObservations => Set<MarketingChannelObservation>();
    public DbSet<MarketingExperiment> MarketingExperiments => Set<MarketingExperiment>();
    public DbSet<MarketingQualificationDefinition> MarketingQualificationDefinitions => Set<MarketingQualificationDefinition>();
    public DbSet<MarketingQualificationEvaluation> MarketingQualificationEvaluations => Set<MarketingQualificationEvaluation>();
    public DbSet<MarketingQualificationFeedback> MarketingQualificationFeedback => Set<MarketingQualificationFeedback>();
    public DbSet<MarketingStrategy> MarketingStrategies => Set<MarketingStrategy>();
    public DbSet<MarketingStrategySegment> MarketingStrategySegments => Set<MarketingStrategySegment>();
    public DbSet<MarketingStrategyCampaignLink> MarketingStrategyCampaignLinks => Set<MarketingStrategyCampaignLink>();
    public DbSet<MarketingIntelligenceRecord> MarketingIntelligenceRecords => Set<MarketingIntelligenceRecord>();
    public DbSet<MarketingIntelligenceReview> MarketingIntelligenceReviews => Set<MarketingIntelligenceReview>();
    public DbSet<MarketingCustomerSegment> MarketingCustomerSegments => Set<MarketingCustomerSegment>();
    public DbSet<MarketingCustomerSegmentVersion> MarketingCustomerSegmentVersions => Set<MarketingCustomerSegmentVersion>();
    public DbSet<MarketingSegmentDimension> MarketingSegmentDimensions => Set<MarketingSegmentDimension>();
    public DbSet<MarketingSegmentSizeEstimate> MarketingSegmentSizeEstimates => Set<MarketingSegmentSizeEstimate>();
    public DbSet<MarketingSegmentEconomicEstimate> MarketingSegmentEconomicEstimates => Set<MarketingSegmentEconomicEstimate>();
    public DbSet<MarketingSegmentScorePolicy> MarketingSegmentScorePolicies => Set<MarketingSegmentScorePolicy>();
    public DbSet<MarketingSegmentScoreDimension> MarketingSegmentScoreDimensions => Set<MarketingSegmentScoreDimension>();
    public DbSet<MarketingSegmentTargetDecision> MarketingSegmentTargetDecisions => Set<MarketingSegmentTargetDecision>();
    public DbSet<MarketingSegmentArtifactMapping> MarketingSegmentArtifactMappings => Set<MarketingSegmentArtifactMapping>();
    public DbSet<MarketingOperatingRun> MarketingOperatingRuns => Set<MarketingOperatingRun>();
    public DbSet<MarketingOperatingAction> MarketingOperatingActions => Set<MarketingOperatingAction>();
    public DbSet<MarketingWorkEvidence> MarketingWorkEvidence => Set<MarketingWorkEvidence>();
    public DbSet<MarketingCompanySignal> MarketingCompanySignals => Set<MarketingCompanySignal>();
    public DbSet<MarketingCreativeAsset> MarketingCreativeAssets => Set<MarketingCreativeAsset>();
    public DbSet<MarketingCreativeAssetScan> MarketingCreativeAssetScans => Set<MarketingCreativeAssetScan>();
    public DbSet<MarketingChannelConnection> MarketingChannelConnections => Set<MarketingChannelConnection>();
    public DbSet<MarketingChannelOAuthSession> MarketingChannelOAuthSessions => Set<MarketingChannelOAuthSession>();
    public DbSet<MarketingChannelDestination> MarketingChannelDestinations => Set<MarketingChannelDestination>();
    public DbSet<MarketingChannelAction> MarketingChannelActions => Set<MarketingChannelAction>();
    public DbSet<MarketingLifecycleJourney> MarketingLifecycleJourneys => Set<MarketingLifecycleJourney>();
    public DbSet<MarketingJourneyEnrollment> MarketingJourneyEnrollments => Set<MarketingJourneyEnrollment>();
    public DbSet<MarketingJourneyInboundEvent> MarketingJourneyInboundEvents => Set<MarketingJourneyInboundEvent>();
    public DbSet<MarketingJourneyStepAttempt> MarketingJourneyStepAttempts => Set<MarketingJourneyStepAttempt>();
    public DbSet<MarketingAttributionResult> MarketingAttributionResults => Set<MarketingAttributionResult>();
    public DbSet<MarketingAttributionTouch> MarketingAttributionTouches => Set<MarketingAttributionTouch>();
    public DbSet<MarketingAttributionModelDefinition> MarketingAttributionModels => Set<MarketingAttributionModelDefinition>();
    public DbSet<MarketingAttributionAllocation> MarketingAttributionAllocations => Set<MarketingAttributionAllocation>();
    public DbSet<MarketingExperimentExposure> MarketingExperimentExposures => Set<MarketingExperimentExposure>();
    public DbSet<MarketingExperimentDecisionRecord> MarketingExperimentDecisions => Set<MarketingExperimentDecisionRecord>();
    public DbSet<MarketingSegmentLearningProposal> MarketingSegmentLearningProposals => Set<MarketingSegmentLearningProposal>();
    public DbSet<MarketingEventTrigger> MarketingEventTriggers => Set<MarketingEventTrigger>();
    public DbSet<SupportCase> SupportCases => Set<SupportCase>();
    public DbSet<SupportDiscordConnection> SupportDiscordConnections => Set<SupportDiscordConnection>();
    public DbSet<SupportDiscordInstallation> SupportDiscordInstallations => Set<SupportDiscordInstallation>();
    public DbSet<SupportDiscordTicket> SupportDiscordTickets => Set<SupportDiscordTicket>();
    public DbSet<SupportDiscordDelivery> SupportDiscordDeliveries => Set<SupportDiscordDelivery>();
    public DbSet<SupportDiscordInboxEvent> SupportDiscordInboxEvents => Set<SupportDiscordInboxEvent>();
    public DbSet<SupportMessage> SupportMessages => Set<SupportMessage>();
    public DbSet<SupportCaseEvent> SupportCaseEvents => Set<SupportCaseEvent>();
    public DbSet<SupportCaseAssignment> SupportCaseAssignments => Set<SupportCaseAssignment>();
    public DbSet<SupportSlaPolicy> SupportSlaPolicies => Set<SupportSlaPolicy>();
    public DbSet<SupportCaseResolution> SupportCaseResolutions => Set<SupportCaseResolution>();
    public DbSet<SupportReplyDraft> SupportReplyDrafts => Set<SupportReplyDraft>();
    public DbSet<SupportRefundRequest> SupportRefundRequests => Set<SupportRefundRequest>();
    public DbSet<SupportKnowledgeGap> SupportKnowledgeGaps => Set<SupportKnowledgeGap>();
    public DbSet<SupportMemoryUpdateJob> SupportMemoryUpdateJobs => Set<SupportMemoryUpdateJob>();
    public DbSet<SupportMemoryObservation> SupportMemoryObservations => Set<SupportMemoryObservation>();
    public DbSet<SupportAgentExecution> SupportAgentExecutions => Set<SupportAgentExecution>();
    public DbSet<AgentOrchestrationRun> AgentOrchestrationRuns => Set<AgentOrchestrationRun>();
    public DbSet<AgentHandoff> AgentHandoffs => Set<AgentHandoff>();
    public DbSet<AgentMemoryCandidate> AgentMemoryCandidates => Set<AgentMemoryCandidate>();
    public DbSet<AgentAiQualityEvent> AgentAiQualityEvents => Set<AgentAiQualityEvent>();
    public DbSet<FinanceAutonomyRun> FinanceAutonomyRuns => Set<FinanceAutonomyRun>();
    public DbSet<FinanceAutonomyRunStep> FinanceAutonomyRunSteps => Set<FinanceAutonomyRunStep>();
    public DbSet<FinanceAutonomyStepAttempt> FinanceAutonomyStepAttempts => Set<FinanceAutonomyStepAttempt>();
    public DbSet<FinanceAutonomyRunHistory> FinanceAutonomyRunHistory => Set<FinanceAutonomyRunHistory>();
    public DbSet<FinanceAutonomyRunSourceReference> FinanceAutonomyRunSources => Set<FinanceAutonomyRunSourceReference>();
    public DbSet<FinanceAutonomyTriggerCursor> FinanceAutonomyTriggerCursors => Set<FinanceAutonomyTriggerCursor>();
    public DbSet<FinanceAutonomyTriggerEvent> FinanceAutonomyTriggerEvents => Set<FinanceAutonomyTriggerEvent>();
    public DbSet<FinanceAutonomyBudgetPolicy> FinanceAutonomyBudgetPolicies => Set<FinanceAutonomyBudgetPolicy>();
    public DbSet<FinanceAutonomyBudgetWindow> FinanceAutonomyBudgetWindows => Set<FinanceAutonomyBudgetWindow>();
    public DbSet<FinanceAutonomyBudgetReservation> FinanceAutonomyBudgetReservations => Set<FinanceAutonomyBudgetReservation>();
    public DbSet<FinanceAutonomyCircuitBreaker> FinanceAutonomyCircuitBreakers => Set<FinanceAutonomyCircuitBreaker>();
    public DbSet<FinanceAutonomyBudgetAlert> FinanceAutonomyBudgetAlerts => Set<FinanceAutonomyBudgetAlert>();

    internal Guid? CurrentCompanyId => _companyContextAccessor?.CompanyId;

    public override int SaveChanges() => SaveChanges(true);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        CaptureSupportStateEvidence();
        EnsureMonthlyReviewsAreImmutable();
        RefreshTaskBusinessAssociations();
        ValidateCompanyOwnedMutations();
        EnsurePostedLedgerIsImmutable();
        ApplyFinanceSourceTrackingDefaults();
        EnsureBankTransactionPostingStates();

        return SaveGenerationProtectedAsync(() => Task.FromResult(base.SaveChanges(acceptAllChangesOnSuccess)), CancellationToken.None).GetAwaiter().GetResult();
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => SaveChangesAsync(true, cancellationToken);

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        CaptureSupportStateEvidence();
        EnsureMonthlyReviewsAreImmutable();
        RefreshTaskBusinessAssociations();
        ValidateCompanyOwnedMutations();
        EnsurePostedLedgerIsImmutable();
        ApplyFinanceSourceTrackingDefaults();
        EnsureBankTransactionPostingStates();
        var companiesToInvalidate = CaptureDashboardInvalidationCompanies();
        var result = await SaveGenerationProtectedAsync(() => base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken), cancellationToken);

        if (_dashboardCacheInvalidator is not null)
        {
            foreach (var companyId in companiesToInvalidate)
            {
                await _dashboardCacheInvalidator.InvalidateAsync(companyId, cancellationToken);
            }
        }

        return result;
    }

    private void EnsureMonthlyReviewsAreImmutable()
    {
        var deletedCompanies = ChangeTracker.Entries<Company>().Where(x => x.State == EntityState.Deleted).Select(x => x.Entity.Id).ToHashSet();
        if (ChangeTracker.Entries<SupportCapacityProposalRevision>().Any(x => x.State == EntityState.Modified || x.State == EntityState.Deleted && !deletedCompanies.Contains(x.Entity.CompanyId)) ||
            ChangeTracker.Entries<SupportIssueGroupingRevision>().Any(x => x.State == EntityState.Modified || x.State == EntityState.Deleted && !deletedCompanies.Contains(x.Entity.CompanyId)) ||
            ChangeTracker.Entries<SupportCaseEvent>().Any(x => (x.Entity.EventType == SupportCaseEventTypes.StateRecorded || x.Entity.EventType == SupportCaseEventTypes.Merged || x.Property(e=>e.EventType).OriginalValue == SupportCaseEventTypes.StateRecorded || x.Property(e=>e.EventType).OriginalValue == SupportCaseEventTypes.Merged) &&
                (x.State == EntityState.Modified || x.State == EntityState.Deleted && !deletedCompanies.Contains(x.Entity.CompanyId))))
            throw new InvalidOperationException("Support planning revisions and recorded state/merge evidence are immutable until company deletion.");
        if (ChangeTracker.Entries<FinanceForecastRevision>().Any(x => x.State == EntityState.Modified || x.State == EntityState.Deleted && !deletedCompanies.Contains(x.Entity.CompanyId)) ||
            ChangeTracker.Entries<FinanceVarianceExplanation>().Any(x => x.State == EntityState.Modified || x.State == EntityState.Deleted && !deletedCompanies.Contains(x.Entity.CompanyId)) ||
            ChangeTracker.Entries<Forecast>().Any(x => (x.Entity.RevisionId.HasValue || x.Property(f => f.RevisionId).OriginalValue.HasValue) &&
                (x.State == EntityState.Modified || x.State == EntityState.Deleted && !deletedCompanies.Contains(x.Entity.CompanyId))))
            throw new InvalidOperationException("Forecast revisions, their native values and variance explanations are immutable until company deletion.");
        if (ChangeTracker.Entries<MarketingBudgetProposalRevision>().Any(x => x.State == EntityState.Modified ||
            x.State == EntityState.Deleted && !deletedCompanies.Contains(x.Entity.CompanyId)))
            throw new InvalidOperationException("Budget proposal revisions are immutable until company deletion.");
        if (ChangeTracker.Entries<SalesCapacityProposalRevision>().Any(x=>x.State==EntityState.Modified || x.State==EntityState.Deleted && !deletedCompanies.Contains(x.Entity.CompanyId))) throw new InvalidOperationException("Capacity proposal revisions are immutable until company deletion.");
        if (ChangeTracker.Entries<MonthlyReviewSnapshot>().Any(x => x.State == EntityState.Modified ||
            x.State == EntityState.Deleted && !deletedCompanies.Contains(x.Entity.CompanyId)))
            throw new InvalidOperationException("Saved monthly reviews are immutable and retained until company deletion.");
    }

    private void RefreshTaskBusinessAssociations()
    {
        ChangeTracker.DetectChanges();
        foreach (var entry in ChangeTracker.Entries<WorkTask>().Where(x => x.State == EntityState.Added ||
            x.State == EntityState.Modified && x.Property(t => t.InputPayload).IsModified))
            entry.Entity.RefreshBusinessAssociations();
    }

    private void CaptureSupportStateEvidence()
    {
        ChangeTracker.DetectChanges();
        var now = _supportClock.GetUtcNow().UtcDateTime;
        foreach (var entry in ChangeTracker.Entries<SupportCase>().Where(x=>x.State==EntityState.Added || x.State==EntityState.Modified && x.Property(c=>c.Status).IsModified).ToArray())
        {
            var c=entry.Entity;
            string? from=entry.State==EntityState.Added ? null : entry.Property(x=>x.Status).OriginalValue;
            if (ChangeTracker.Entries<SupportCaseEvent>().Any(x=>x.State==EntityState.Added && x.Entity.SupportCaseId==c.Id && x.Entity.EventType==SupportCaseEventTypes.StateRecorded && x.Entity.FromStatus==from && x.Entity.ToStatus==c.Status)) continue;
            var originalCreation=entry.State==EntityState.Added && c.Status==SupportCaseStatuses.New && c.CreatedUtc<=now && now-c.CreatedUtc<TimeSpan.FromMinutes(1);
            var sequence=checked(entry.Property(x=>x.StateRevision).OriginalValue+1);
            entry.Property(x=>x.StateRevision).CurrentValue=sequence;
            SupportCaseEvents.Add(new SupportCaseEvent(Guid.NewGuid(),c.CompanyId,c.Id,SupportCaseEventTypes.StateRecorded,
                "Case state recorded for service history.","system",null,originalCreation?c.CreatedUtc:now,
                fromStatus:from,toStatus:c.Status,isStateBaseline:entry.State==EntityState.Added && !originalCreation,stateSequence:sequence));
        }
    }

    private void EnsureBankTransactionPostingStates()
    {
        var trackedStates = ChangeTracker.Entries<BankTransactionPostingStateRecord>()
            .Where(entry => entry.State != EntityState.Deleted)
            .Select(entry => (entry.Entity.CompanyId, entry.Entity.BankTransactionId))
            .ToHashSet();

        var addedTransactions = ChangeTracker.Entries<BankTransaction>()
            .Where(entry => entry.State == EntityState.Added)
            .Select(entry => entry.Entity)
            .ToList();

        foreach (var transaction in addedTransactions)
        {
            var key = (transaction.CompanyId, transaction.Id);
            if (trackedStates.Contains(key))
            {
                continue;
            }

            BankTransactionPostingStateRecords.Add(new BankTransactionPostingStateRecord(
                Guid.NewGuid(),
                transaction.CompanyId,
                transaction.Id,
                BankTransactionMatchingStatuses.Unmatched,
                BankTransactionPostingStates.SkippedUnmatched,
                0,
                transaction.CreatedUtc,
                "created_without_payment_match"));
        }
    }

    private void ApplyFinanceSourceTrackingDefaults()
    {
        foreach (var entry in ChangeTracker.Entries().Where(entry => entry.State == EntityState.Added))
        {
            var sourceMetadata = entry.Metadata.FindProperty("SourceType");
            if (sourceMetadata is null || sourceMetadata.ClrType != typeof(string))
            {
                continue;
            }

            var sourceProperty = entry.Property("SourceType");
            var currentSource = sourceProperty.CurrentValue as string;
            if (!string.IsNullOrWhiteSpace(currentSource) &&
                !currentSource.Equals(FinanceRecordSourceTypes.Manual, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var simulationEventProperty = entry.Metadata.FindProperty("SourceSimulationEventRecordId");
            if (simulationEventProperty is not null &&
                entry.Property("SourceSimulationEventRecordId").CurrentValue is Guid simulationEventId &&
                simulationEventId != Guid.Empty)
            {
                // Simulation-created records must stay distinguishable from manual and Fortnox-synced records.
                sourceProperty.CurrentValue = FinanceRecordSourceTypes.Simulation;
                continue;
            }

            if (string.IsNullOrWhiteSpace(currentSource))
            {
                sourceProperty.CurrentValue = FinanceRecordSourceTypes.Manual;
            }
        }
    }

    private void ValidateCompanyOwnedMutations()
    {
        var currentCompanyId = CurrentCompanyId;
        if (!currentCompanyId.HasValue)
        {
            return;
        }

        var invalidEntry = ChangeTracker.Entries<ICompanyOwnedEntity>()
            .FirstOrDefault(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted &&
                entry.Entity.CompanyId != currentCompanyId.Value);

        if (invalidEntry is not null)
        {
            throw new InvalidOperationException("Tenant-scoped records cannot be changed from a different company context.");
        }
    }

    private void EnsurePostedLedgerIsImmutable()
    {
        var changedDimensionLineIds = ChangeTracker.Entries<LedgerEntryLineDimension>()
            .Where(entry => entry.State is EntityState.Modified or EntityState.Deleted)
            .Select(entry => entry.Entity.LedgerEntryLineId)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();
        var dimensionEntryIds = changedDimensionLineIds.Length == 0
            ? []
            : LedgerEntryLines.IgnoreQueryFilters().AsNoTracking()
                .Where(line => changedDimensionLineIds.Contains(line.Id))
                .Select(line => line.LedgerEntryId)
                .ToArray();
        var changedEntryIds = ChangeTracker.Entries<LedgerEntry>()
            .Where(entry => entry.State is EntityState.Modified or EntityState.Deleted)
            .Select(entry => entry.Entity.Id)
            .Concat(ChangeTracker.Entries<LedgerEntryLine>()
                .Where(entry => entry.State is EntityState.Modified or EntityState.Deleted)
                .Select(entry => entry.Entity.LedgerEntryId))
            .Concat(ChangeTracker.Entries<LedgerEntrySourceMapping>()
                .Where(entry => entry.State is EntityState.Modified or EntityState.Deleted)
                .Select(entry => entry.Entity.LedgerEntryId))
            .Concat(ChangeTracker.Entries<LedgerEntryEvidenceLink>()
                .Where(entry => entry.State is EntityState.Modified or EntityState.Deleted)
                .Select(entry => entry.Entity.LedgerEntryId))
            .Concat(dimensionEntryIds)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();

        if (changedEntryIds.Length == 0)
        {
            return;
        }

        var trackedPosted = ChangeTracker.Entries<LedgerEntry>()
            .Any(entry => changedEntryIds.Contains(entry.Entity.Id) &&
                !string.IsNullOrWhiteSpace(entry.Entity.IdempotencyKey) &&
                (LedgerEntryStatuses.IsPosted(entry.OriginalValues.GetValue<string>(nameof(LedgerEntry.Status))) ||
                 LedgerEntryStatuses.IsPosted(entry.Entity.Status)));
        var persistedPosted = LedgerEntries
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Any(entry => changedEntryIds.Contains(entry.Id) &&
                entry.Status == LedgerEntryStatuses.Posted &&
                entry.IdempotencyKey != null);

        if (trackedPosted || persistedPosted)
        {
            throw new InvalidOperationException("Posted journal entries and their lines cannot be changed or deleted. Create a correction instead.");
        }
    }

    private IReadOnlyList<Guid> CaptureDashboardInvalidationCompanies() =>
        ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Where(entry =>
                entry.Entity is ApprovalTask ||
                entry.Entity is WorkTask ||
                entry.Entity is ApprovalRequest ||
                entry.Entity is Agent ||
                entry.Entity is ActivityEvent ||
                entry.Entity is ToolExecutionAttempt ||
                entry.Entity is TriggerExecutionAttempt ||
                entry.Entity is WorkflowDefinition ||
                entry.Entity is WorkflowInstance ||
                entry.Entity is WorkflowException ||
                entry.Entity is CompanyBriefing ||
                entry.Entity is CompanyBriefingSection ||
                entry.Entity is CompanyBriefingContribution ||
                entry.Entity is CompanyBriefingSeverityRule ||
                entry.Entity is CompanyBriefingUpdateJob ||
                entry.Entity is UserBriefingPreference ||
                entry.Entity is TenantBriefingDefault ||
                entry.Entity is DashboardDepartmentConfig ||
                entry.Entity is DashboardWidgetConfig ||
                entry.Entity is CompanyResponsibilityAssignment ||
                entry.Entity is Alert ||
                entry.Entity is FinanceAccount ||
                entry.Entity is AccountingConfiguration ||
                entry.Entity is AccountingConfigurationAccountRole ||
                entry.Entity is CompanyCurrencyDefinition ||
                entry.Entity is ExchangeRateSource ||
                entry.Entity is ExchangeRateSet ||
                entry.Entity is ExchangeRateObservation ||
                entry.Entity is ExchangeRateEvidence ||
                entry.Entity is ExchangeRateConversion ||
                entry.Entity is ExchangeRateConversionLeg ||
                entry.Entity is ExchangeRateRefreshJob ||
                entry.Entity is CurrencyRevaluationRun ||
                entry.Entity is CurrencyRevaluationPopulationItem ||
                entry.Entity is CurrencyRevaluationRateBinding ||
                entry.Entity is CurrencyRevaluationProposalLine ||
                entry.Entity is CurrencyRevaluationReview ||
                entry.Entity is CurrencyRevaluationReconciliation ||
                entry.Entity is CurrencyRevaluationAccountPolicy ||
                entry.Entity is CurrencyRevaluationSchedule ||
                entry.Entity is AccountingPolicyPackSelection ||
                entry.Entity is CompanyStatutoryProfile ||
                entry.Entity is AccountingAuthorityPeriod ||
                entry.Entity is AccountingProviderSwitch ||
                entry.Entity is AccountingProviderSwitchAssessment ||
                entry.Entity is AccountingProviderSwitchCapability ||
                entry.Entity is AccountingProviderSwitchDataset ||
                entry.Entity is AccountingProviderSwitchGap ||
                entry.Entity is AccountingProviderSwitchStagedRecord ||
                entry.Entity is AccountingProviderSwitchMappingSet ||
                entry.Entity is AccountingProviderSwitchMappingDecision ||
                entry.Entity is AccountingProviderSwitchMappingRecord ||
                entry.Entity is AccountingProviderSwitchRehearsal ||
                entry.Entity is AccountingProviderSwitchRehearsalInput ||
                entry.Entity is AccountingProviderSwitchRehearsalDatasetResult ||
                entry.Entity is AccountingProviderSwitchReconciliationCheck ||
                entry.Entity is AccountingProviderSwitchManualEvidence ||
                entry.Entity is AccountingProviderSwitchCutoverPlan ||
                entry.Entity is AccountingProviderSwitchPlanApproval ||
                entry.Entity is AccountingProviderSwitchPreparation ||
                entry.Entity is AccountingProviderSwitchReadinessCheck ||
                entry.Entity is AccountingProviderSwitchNativeCandidate ||
                entry.Entity is AccountingProviderSwitchCandidateValidation ||
                entry.Entity is AccountingProviderSwitchArchiveDependency ||
                entry.Entity is AccountingProviderSwitchTargetTransferBatch ||
                entry.Entity is AccountingProviderSwitchTargetTransferItem ||
                entry.Entity is AccountingProviderSwitchTargetTransferAttempt ||
                entry.Entity is AccountingProviderSwitchTargetAcknowledgement ||
                entry.Entity is AccountingProviderSwitchCutoverExecution ||
                entry.Entity is AccountingProviderSwitchFinalSnapshot ||
                entry.Entity is AccountingProviderSwitchFinalCheck ||
                entry.Entity is AccountingProviderSwitchActivationApproval ||
                entry.Entity is AccountingProviderSwitchNativeMaterialization ||
                entry.Entity is AccountingProviderSwitchMonitoringRun ||
                entry.Entity is AccountingProviderSwitchMonitoringCheck ||
                entry.Entity is AccountingProviderSwitchMonitoringIncident ||
                entry.Entity is AccountingProviderExport ||
                entry.Entity is Payment ||
                entry.Entity is Budget ||
                entry.Entity is Forecast ||
                entry.Entity is CompanyBankAccount ||
                entry.Entity is BankTransaction ||
                entry.Entity is BankTransactionPaymentLink ||
                entry.Entity is BankTransactionPostingStateRecord ||
                entry.Entity is BankStatementImport ||
                entry.Entity is BankStatementImportRow ||
                entry.Entity is BankReconciliationFollowUp ||
                entry.Entity is TreasuryTransfer ||
                entry.Entity is BankAdjustment ||
                entry.Entity is CardSettlement ||
                entry.Entity is PayoutSettlement ||
                entry.Entity is TreasurySourceEvidence ||
                entry.Entity is TreasurySourceEvent ||
                entry.Entity is TreasurySourceLedgerLink ||
                entry.Entity is PaymentBeneficiaryProfile ||
                entry.Entity is PaymentBatch ||
                entry.Entity is PaymentBatchObligationLink ||
                entry.Entity is PaymentBeneficiarySnapshot ||
                entry.Entity is PaymentInstruction ||
                entry.Entity is PaymentBatchValidationResult ||
                entry.Entity is PaymentBatchValidationIssue ||
                entry.Entity is PaymentBatchExportArtifact ||
                entry.Entity is PaymentBatchApprovalBinding ||
                entry.Entity is PaymentBatchOperation ||
                entry.Entity is PaymentCashLedgerLink ||
                entry.Entity is BankTransactionCashLedgerLink ||
                entry.Entity is PaymentAllocation ||
                entry.Entity is FinanceTransaction ||
                entry.Entity is FinanceInvoice ||
                entry.Entity is FinanceBill ||
                entry.Entity is FinanceAsset ||
                entry.Entity is FinanceBalance ||
                entry.Entity is FinanceCounterparty ||
                entry.Entity is CustomerInvoiceDraft ||
                entry.Entity is CustomerInvoiceDraftLine ||
                entry.Entity is CustomerInvoiceDraftEvidenceLink ||
                entry.Entity is CustomerInvoiceDraftOperation ||
                entry.Entity is CustomerInvoiceSchedule ||
                entry.Entity is CustomerInvoiceScheduleLine ||
                entry.Entity is CustomerInvoiceScheduleEvidenceLink ||
                entry.Entity is CustomerInvoiceScheduleOccurrence ||
                entry.Entity is CustomerInvoiceScheduleOperation ||
                entry.Entity is CustomerInvoiceRenderedArtifact ||
                entry.Entity is CustomerInvoiceEmailDelivery ||
                entry.Entity is CustomerInvoiceElectronicDelivery ||
                entry.Entity is CustomerInvoiceElectronicDeliveryEvent ||
                entry.Entity is FinancePolicyConfiguration ||
                entry.Entity is FinanceSeedAnomaly ||
                entry.Entity is FinanceSimulationStepLog ||
                entry.Entity is FiscalPeriod ||
                entry.Entity is FinanceAgentInsight ||
                entry.Entity is LedgerEntry ||
                entry.Entity is LedgerEntrySourceMapping ||
                entry.Entity is LedgerEntryLine ||
                entry.Entity is VoucherSeries ||
                entry.Entity is VoucherSequence ||
                entry.Entity is LedgerPostingIdentity ||
                entry.Entity is ManualJournalDraft ||
                entry.Entity is ManualJournalDraftLine ||
                entry.Entity is ManualJournalEvidenceLink ||
                entry.Entity is ManualJournalOperation ||
                entry.Entity is AccountingSchedule ||
                entry.Entity is AccountingScheduleVersion ||
                entry.Entity is AccountingScheduleLine ||
                entry.Entity is AccountingScheduleLineDimension ||
                entry.Entity is AccountingScheduleEvidenceLink ||
                entry.Entity is AccountingScheduleApprovalBinding ||
                entry.Entity is AccountingScheduleOccurrence ||
                entry.Entity is AccountingScheduleOccurrenceException ||
                entry.Entity is AccountingScheduleOperation ||
                entry.Entity is AccountingCloseTemplate ||
                entry.Entity is AccountingCloseTemplateVersion ||
                entry.Entity is AccountingCloseTemplateSection ||
                entry.Entity is AccountingCloseTaskDefinition ||
                entry.Entity is AccountingCloseTaskDefinitionDependency ||
                entry.Entity is AccountingCloseEvidenceRequirement ||
                entry.Entity is AccountingCloseTemplateHistory ||
                entry.Entity is AccountingCloseInstance ||
                entry.Entity is AccountingCloseTask ||
                entry.Entity is AccountingCloseTaskDependency ||
                entry.Entity is AccountingCloseTaskEvidence ||
                entry.Entity is AccountingCloseTaskNote ||
                entry.Entity is AccountingCloseTaskBlocker ||
                entry.Entity is AccountingCloseStatusHistory ||
                entry.Entity is AccountingCloseOperation ||
                entry.Entity is LedgerEntryEvidenceLink ||
                entry.Entity is CustomerInvoiceAccountingProfile ||
                entry.Entity is CustomerInvoiceAccountingLine ||
                entry.Entity is SupplierBillAccountingProfile ||
                entry.Entity is SupplierBillAccountingLine ||
                entry.Entity is TrialBalanceSnapshot ||
                entry.Entity is FinancialStatementSnapshot ||
                entry.Entity is FinancialStatementSnapshotLine ||
                entry.Entity is FinancialReportSuiteSnapshot ||
                entry.Entity is ReportDefinition ||
                entry.Entity is ReportDefinitionVersion ||
                entry.Entity is ReportDefinitionSection ||
                entry.Entity is ReportDefinitionLine ||
                entry.Entity is ReportDefinitionAccountGroup ||
                entry.Entity is ReportDefinitionAccountGroupMember ||
                entry.Entity is ReportDefinitionComparison ||
                entry.Entity is ReportDefinitionValidationResult ||
                entry.Entity is ReportDefinitionValidationIssue ||
                entry.Entity is ReportDefinitionApproval ||
                entry.Entity is ReportDefinitionCommandReceipt ||
                entry.Entity is AccountingTaxReview ||
                entry.Entity is VatFilingPeriod ||
                entry.Entity is VatReturn ||
                entry.Entity is VatReturnBoxResult ||
                entry.Entity is VatReturnSourceContribution ||
                entry.Entity is VatReturnValidationIssue ||
                entry.Entity is VatReturnReview ||
                entry.Entity is AccountingPeriodHistory ||
                entry.Entity is AccountingExportJob ||
                entry.Entity is MailboxConnection ||
                entry.Entity is MailboxOAuthAuthorizationState ||
                entry.Entity is FortnoxConnection ||
                entry.Entity is FortnoxOAuthState ||
                entry.Entity is FortnoxSyncHistory ||
                entry.Entity is FortnoxExternalReference ||
                entry.Entity is EmailIngestionRun ||
                entry.Entity is EmailMessageSnapshot ||
                entry.Entity is BillDuplicateCheck ||
                entry.Entity is NormalizedBillExtraction ||
                entry.Entity is DetectedBill ||
                entry.Entity is DetectedBillField ||
                entry.Entity is FinanceBillReviewState ||
                entry.Entity is FinanceBillReviewAction ||
                entry.Entity is BillApprovalProposal ||
                entry.Entity is SupplierInvoicePaymentProposal ||
                entry.Entity is SupplierInvoiceSourceDocumentAttachment ||
                entry.Entity is SupplierInvoiceDraftAction ||
                entry.Entity is SupplierInvoiceCorrectionAction ||
                entry.Entity is SupplierInvoiceEnrichmentAction ||
                entry.Entity is EmailAttachmentSnapshot ||
                entry.Entity is SimulationCashDeltaRecord ||
                entry.Entity is SimulationEventRecord ||
                entry.Entity is FinanceIntegrationConnection ||
                entry.Entity is FinanceIntegrationToken ||
                entry.Entity is FinanceIntegrationSyncState ||
                entry.Entity is FinanceIntegrationWriteCommandRecord ||
                entry.Entity is FinanceExternalReference ||
                entry.Entity is FinanceIntegrationAuditEvent ||
                entry.Entity is FinanceIntegrationWriteCommandRecord ||
                entry.Entity is Lead ||
                entry.Entity is Deal ||
                entry.Entity is Contact ||
                entry.Entity is CustomerCompany ||
                entry.Entity is SalesActivity ||
                entry.Entity is SalesPipelineStage ||
                entry.Entity is SalesAgentRecommendation ||
                entry.Entity is SalesMeetingInvitation ||
                entry.Entity is SalesMeetingChangeRequest ||
                entry.Entity is SalesMeetingSession ||
                entry.Entity is SalesPresentationDeck ||
                entry.Entity is SalesPresentationSlide ||
                entry.Entity is SalesPresentationPreset ||
                entry.Entity is SalesPresentationPresetVersion ||
                entry.Entity is SalesPresentationPresetAsset ||
                entry.Entity is SalesPresentationPresetSlide ||
                entry.Entity is SalesPresentationRun ||
                entry.Entity is SalesPresentationRunArtifact ||
                entry.Entity is SalesCampaignPresentationActivity ||
                entry.Entity is SalesCampaignPresentationRun ||
                entry.Entity is SalesMeetingArtifact ||
                entry.Entity is SalesMeetingTranscriptSegment ||
                entry.Entity is SalesMeetingQuestion ||
                entry.Entity is SalesMeetingQuestionEvidence ||
                entry.Entity is SalesMeetingObservation ||
                entry.Entity is SalesMeetingActionItem ||
                entry.Entity is SalesMeetingMinutes ||
                entry.Entity is SalesMeetingMinutesItem ||
                entry.Entity is SalesMeetingInternalIntelligence ||
                entry.Entity is SalesMeetingInternalIntelligenceItem ||
                entry.Entity is SalesMeetingChangeProposal ||
                entry.Entity is SalesMeetingTranscriptSubscription ||
                entry.Entity is SalesMeetingTranscriptIngestion ||
                entry.Entity is SalesMeetingProviderTranscript ||
                entry.Entity is SalesMeetingTranscriptProvenance ||
                entry.Entity is TeamsTenantRegistration ||
                entry.Entity is TeamsAdminConsentSession ||
                entry.Entity is SalesAutomationPolicy ||
                entry.Entity is SalesSequence ||
                entry.Entity is SalesSequenceStep ||
                entry.Entity is SalesCampaign ||
                entry.Entity is SalesCampaignContact ||
                entry.Entity is SalesCampaignObjective ||
                entry.Entity is SalesCampaignOffer ||
                entry.Entity is SalesCampaignAudienceSegment ||
                entry.Entity is SalesCampaignAudienceSnapshot ||
                entry.Entity is SalesCampaignAudienceMember ||
                entry.Entity is SalesCampaignMilestone ||
                entry.Entity is SalesCampaignActivity ||
                entry.Entity is SalesCampaignKpiDefinition ||
                entry.Entity is SalesCampaignKpiSnapshot ||
                entry.Entity is SalesCampaignCost ||
                entry.Entity is SalesSequenceExecution ||
                entry.Entity is SalesSequenceExecutionStep ||
                entry.Entity is SalesMessagePerformance ||
                entry.Entity is OutboundMessageReview ||
                entry.Entity is WebsiteLeadSubmission ||
                entry.Entity is SalesActionApproval ||
                entry.Entity is SalesFinanceHandoff ||
                entry.Entity is SalesEmailLink ||
                entry.Entity is DealIntelligenceSignal ||
                entry.Entity is MarketingObjective ||
                entry.Entity is MarketingPlan ||
                entry.Entity is MarketingPlanObjective ||
                entry.Entity is MarketingPlanSegment ||
                entry.Entity is MarketingPlanCampaign ||
                entry.Entity is MarketingPlanCampaignSegment ||
                entry.Entity is MarketingContentBrief ||
                entry.Entity is MarketingContentVariant ||
                entry.Entity is MarketingSalesHandoff ||
                entry.Entity is MarketingChannelObservation ||
                entry.Entity is MarketingExperiment ||
                entry.Entity is MarketingQualificationDefinition ||
                entry.Entity is MarketingQualificationEvaluation ||
                entry.Entity is MarketingQualificationFeedback ||
                entry.Entity is SupportCase ||
                entry.Entity is SupportMessage ||
                entry.Entity is SupportCaseEvent ||
                entry.Entity is SupportCaseAssignment ||
                entry.Entity is SupportSlaPolicy ||
                entry.Entity is SupportCaseResolution ||
                entry.Entity is SupportReplyDraft ||
                entry.Entity is SupportRefundRequest ||
                entry.Entity is SupportKnowledgeGap)
            .Select(entry =>
            {
                var property = entry.Properties.FirstOrDefault(x => x.Metadata.Name == nameof(ICompanyOwnedEntity.CompanyId));
                return property?.CurrentValue is Guid companyId ? companyId : Guid.Empty;
            })
            .Where(companyId => companyId != Guid.Empty)
            .Distinct()
            .ToArray();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(VirtualCompanyDbContext).Assembly);
        modelBuilder.Entity<ProductFeedback>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ProductRoadmapItem>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportCustomerAccess>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportCustomerArticle>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportMailAttachment>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportIntakeFailure>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ReportRun>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ReportArtifact>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ReportSchedule>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TestCompanySchedule>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TestCompanyScheduleOccurrence>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SimulatedBankBinding>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SimulatedBankTransaction>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SimulatedBankPayment>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TestCompanyAccountingBinding>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TestCompanyAccountingExportIntent>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TestCompanyRun>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TestCompanyExecutionAttempt>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TestCompanyRunStep>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TestCompanyRunRecord>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TestCompanyProfile>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TestCompanyActionPolicy>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TestCompanyApprovedRecipient>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TestCompanyApprovedConnection>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<DecisionWorkOrigin>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BriefingCadenceDelivery>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<DecisionWorkCollaborator>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesBrowserRoom>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesRoomFloor>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesRoomPlaybackStopAcknowledgement>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesRoomInvitationGrant>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesRoomParticipant>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesRoomConsent>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesRoomOperation>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesRoomProviderEvent>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);

        ApplySqliteCompatibilityMappings(modelBuilder);
        modelBuilder.Entity<CompanyOwnedNote>()
            .HasQueryFilter(note =>
                CurrentCompanyId != null && note.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<DemoScenarioRun>()
            .HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<DemoScenarioCommandExecution>()
            .HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BackgroundExecution>()
            .HasQueryFilter(execution =>
                CurrentCompanyId != null && execution.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BackgroundExecutionAttempt>()
            .HasQueryFilter(attempt =>
                CurrentCompanyId != null && attempt.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ExecutionExceptionRecord>()
            .HasQueryFilter(executionException =>
                CurrentCompanyId != null && executionException.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AuditEvent>()
            .HasQueryFilter(auditEvent =>
                CurrentCompanyId != null && auditEvent.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ActivityEvent>()
            .HasQueryFilter(activityEvent =>
                CurrentCompanyId != null && activityEvent.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<Agent>()
            .HasQueryFilter(agent =>
                CurrentCompanyId != null && agent.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyResponsibilityAssignment>()
            .HasQueryFilter(assignment =>
                CurrentCompanyId != null && assignment.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyGoal>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyOperatingConfiguration>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<OperatingCycle>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<OperatingPlan>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<OperatingInitiative>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<OperatingPlanDependency>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<OperatingDecision>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<OperatingValidationResult>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<OperatingReview>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<OperatingSnapshot>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupplierApprovalAutomationRule>()
            .HasQueryFilter(rule =>
                CurrentCompanyId != null && rule.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupplierSubscription>()
            .HasQueryFilter(subscription =>
                CurrentCompanyId != null && subscription.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupplierSubscriptionBillMatch>()
            .HasQueryFilter(match =>
                CurrentCompanyId != null && match.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupplierSubscriptionIntakeProposal>()
            .HasQueryFilter(proposal =>
                CurrentCompanyId != null && proposal.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerBillingProfile>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerBillingProfileVersion>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerBillingSourceConflict>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerDuplicateCandidate>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerCounterpartyRedirect>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceCustomerSnapshot>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceRenderedArtifact>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceEmailDelivery>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceElectronicDelivery>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceElectronicDeliveryEvent>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceCorrection>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceRefundExecution>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceCorrectionAllocationAdjustment>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerCollectionPolicy>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerCollectionPolicyStage>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerCollectionPolicyException>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerStatementSnapshot>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerStatementItem>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerCollectionCase>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerCollectionAction>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerReminderDraft>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerReminderDelivery>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerCollectionWorkerLease>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingInvitation>()
            .HasQueryFilter(invitation =>
                CurrentCompanyId != null && invitation.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingChangeRequest>()
            .HasQueryFilter(changeRequest =>
                CurrentCompanyId != null && changeRequest.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingSession>()
            .HasQueryFilter(session =>
                CurrentCompanyId != null && session.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesNarrationRevision>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesNarrationAsset>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesNarrationSegment>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesNarrationAttempt>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesPresentationDeck>()
            .HasQueryFilter(deck => CurrentCompanyId != null && deck.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesPresentationSlide>()
            .HasQueryFilter(slide => CurrentCompanyId != null && slide.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesPresentationPreset>()
            .HasQueryFilter(preset => CurrentCompanyId != null && preset.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesPresentationPresetVersion>()
            .HasQueryFilter(version => CurrentCompanyId != null && version.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesPresentationPresetAsset>()
            .HasQueryFilter(asset => CurrentCompanyId != null && asset.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesPresentationPresetSlide>()
            .HasQueryFilter(slide => CurrentCompanyId != null && slide.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesPresentationRun>()
            .HasQueryFilter(run => CurrentCompanyId != null && run.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesPresentationRunArtifact>()
            .HasQueryFilter(artifact => CurrentCompanyId != null && artifact.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesPresentationLegacyCompatibilityRecord>()
            .HasQueryFilter(record => CurrentCompanyId != null && record.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesCampaignPresentationActivity>()
            .HasQueryFilter(configuration => CurrentCompanyId != null && configuration.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesCampaignPresentationRun>()
            .HasQueryFilter(run => CurrentCompanyId != null && run.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingArtifact>()
            .HasQueryFilter(artifact => CurrentCompanyId != null && artifact.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingTranscriptSegment>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingQuestion>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingQuestionEvidence>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingObservation>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingActionItem>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingMinutes>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingMinutesItem>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingInternalIntelligence>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingInternalIntelligenceItem>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingChangeProposal>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingVoiceSession>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingVoiceEventReceipt>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingTranscriptSubscription>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingTranscriptIngestion>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingProviderTranscript>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMeetingTranscriptProvenance>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TeamsTenantRegistration>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TeamsAdminConsentSession>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TeamsMeetingCall>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TeamsCallNotificationReceipt>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AgentOrchestrationRun>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AgentHandoff>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AgentMemoryCandidate>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AgentAiQualityEvent>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAutonomyRun>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAutonomyRunStep>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAutonomyStepAttempt>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAutonomyRunHistory>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAutonomyRunSourceReference>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAutonomyTriggerCursor>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAutonomyTriggerEvent>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAutonomyBudgetPolicy>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAutonomyBudgetWindow>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAutonomyBudgetReservation>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAutonomyCircuitBreaker>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAutonomyBudgetAlert>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesAcquisitionCampaign>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesSourceTouch>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesSourceAttribution>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesContactPermission>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ToolExecutionAttempt>()
            .HasQueryFilter(attempt =>
                CurrentCompanyId != null && attempt.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AgentScheduledTrigger>()
            .HasQueryFilter(trigger =>
                CurrentCompanyId != null && trigger.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TriggerExecutionAttempt>()
            .HasQueryFilter(attempt =>
                CurrentCompanyId != null && attempt.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AgentScheduledTriggerEnqueueWindow>()
            .HasQueryFilter(window =>
                CurrentCompanyId != null && window.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<WorkTask>()
            .HasQueryFilter(task =>
                CurrentCompanyId != null && task.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AgentTaskCreationDedupeRecord>()
            .HasQueryFilter(record =>
                CurrentCompanyId != null && record.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ApprovalRequest>()
            .HasQueryFilter(request =>
                CurrentCompanyId != null && request.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ApprovalStep>()
            .HasQueryFilter(step =>
                CurrentCompanyId != null && step.Approval.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ApprovalTask>()
            .HasQueryFilter(task =>
                CurrentCompanyId != null && task.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<Conversation>()
            .HasQueryFilter(conversation =>
                CurrentCompanyId != null && conversation.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<Message>()
            .HasQueryFilter(message =>
                CurrentCompanyId != null && message.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ConversationTaskLink>()
            .HasQueryFilter(link =>
                CurrentCompanyId != null && link.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<GuidedWorkSession>()
            .HasQueryFilter(session =>
                CurrentCompanyId != null && session.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<GuidedDraftField>()
            .HasQueryFilter(field =>
                CurrentCompanyId != null && field.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<GuidedSessionOperation>()
            .HasQueryFilter(operation =>
                CurrentCompanyId != null && operation.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<GuidedVoiceBinding>()
            .HasQueryFilter(binding =>
                CurrentCompanyId != null && binding.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyBriefing>()
            .HasQueryFilter(briefing =>
                CurrentCompanyId != null && briefing.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyBriefingSection>()
            .HasQueryFilter(section =>
                CurrentCompanyId != null && section.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyBriefingContribution>()
            .HasQueryFilter(contribution =>
                CurrentCompanyId != null && contribution.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyBriefingUpdateJob>()
            .HasQueryFilter(job =>
                CurrentCompanyId != null && job.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyBriefingDeliveryPreference>()
            .HasQueryFilter(preference =>
                CurrentCompanyId != null && preference.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyBriefingSeverityRule>()
            .HasQueryFilter(rule =>
                CurrentCompanyId != null && rule.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<UserBriefingPreference>()
            .HasQueryFilter(preference =>
                CurrentCompanyId != null && preference.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TenantBriefingDefault>()
            .HasQueryFilter(defaults =>
                CurrentCompanyId != null && defaults.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyNotification>()
            .HasQueryFilter(notification =>
                CurrentCompanyId != null && notification.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ProactiveMessage>()
            .HasQueryFilter(message =>
                CurrentCompanyId != null && message.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ProactiveMessagePolicyDecision>()
            .HasQueryFilter(decision =>
                CurrentCompanyId != null && decision.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<WorkflowDefinition>()
            .HasQueryFilter(definition =>
                CurrentCompanyId != null && (definition.CompanyId == CurrentCompanyId || definition.CompanyId == null));
        modelBuilder.Entity<WorkflowTrigger>()
            .HasQueryFilter(trigger =>
                CurrentCompanyId != null && trigger.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<WorkflowInstance>()
            .HasQueryFilter(instance =>
                CurrentCompanyId != null && instance.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ProcessedWorkflowTriggerEvent>()
            .HasQueryFilter(processedEvent =>
                CurrentCompanyId != null && processedEvent.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<WorkflowException>()
            .HasQueryFilter(workflowException =>
                CurrentCompanyId != null && workflowException.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ConditionTriggerEvaluation>()
            .HasQueryFilter(evaluation =>
                CurrentCompanyId != null && evaluation.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyKnowledgeDocument>()
            .HasQueryFilter(document =>
                CurrentCompanyId != null && document.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyDocumentRepositoryConnection>()
            .HasQueryFilter(connection =>
                CurrentCompanyId != null && connection.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyDocumentRepositoryAgentGrant>()
            .HasQueryFilter(grant =>
                CurrentCompanyId != null && grant.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyDocumentRepositoryOnboardingSession>()
            .HasQueryFilter(session =>
                CurrentCompanyId != null && session.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyDocumentRepositoryImportJob>()
            .HasQueryFilter(job =>
                CurrentCompanyId != null && job.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyDocumentRepositoryImportItem>()
            .HasQueryFilter(item =>
                CurrentCompanyId != null && item.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyKnowledgeDocumentRemoteSource>()
            .HasQueryFilter(source =>
                CurrentCompanyId != null && source.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyDocumentRepositorySynchronizationJob>()
            .HasQueryFilter(job =>
                CurrentCompanyId != null && job.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyDocumentRepositoryTrackedItem>()
            .HasQueryFilter(item =>
                CurrentCompanyId != null && item.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyKnowledgeChunk>()
            .HasQueryFilter(chunk =>
                CurrentCompanyId != null && chunk.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyDocumentPublicationRequest>()
            .HasQueryFilter(request =>
                CurrentCompanyId != null && request.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MemoryItem>()
            .HasQueryFilter(memoryItem =>
                CurrentCompanyId != null && memoryItem.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerMemoryProfile>()
            .HasQueryFilter(profile =>
                CurrentCompanyId != null && profile.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerMemoryProfileConversation>()
            .HasQueryFilter(link =>
                CurrentCompanyId != null && link.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerMemoryProfileDeal>()
            .HasQueryFilter(link =>
                CurrentCompanyId != null && link.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerMemoryProfileEngagementAttribute>()
            .HasQueryFilter(attribute =>
                CurrentCompanyId != null && attribute.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerMemoryProfilePreference>()
            .HasQueryFilter(preference =>
                CurrentCompanyId != null && preference.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerMemoryProfilePriceSignal>()
            .HasQueryFilter(signal =>
                CurrentCompanyId != null && signal.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerMemoryProfileIndustrySignal>()
            .HasQueryFilter(signal =>
                CurrentCompanyId != null && signal.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<DealIntelligenceSignal>()
            .HasQueryFilter(signal =>
                CurrentCompanyId != null && signal.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ContextRetrieval>()
            .HasQueryFilter(retrieval =>
                CurrentCompanyId != null && retrieval.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ContextRetrievalSource>()
            .HasQueryFilter(source =>
                CurrentCompanyId != null && source.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<Alert>()
            .HasQueryFilter(alert =>
                CurrentCompanyId != null && alert.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<Escalation>()
            .HasQueryFilter(escalation =>
                CurrentCompanyId != null && escalation.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<DashboardDepartmentConfig>()
            .HasQueryFilter(config =>
                CurrentCompanyId != null && config.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<DashboardWidgetConfig>()
            .HasQueryFilter(config =>
                CurrentCompanyId != null && config.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<InsightAcknowledgment>()
            .HasQueryFilter(acknowledgment =>
                CurrentCompanyId != null && acknowledgment.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAccount>()
            .HasQueryFilter(account =>
                CurrentCompanyId != null && account.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingAccountLifecycleHistory>()
            .HasQueryFilter(history =>
                CurrentCompanyId != null && history.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingSeriesPolicy>()
            .HasQueryFilter(policy =>
                CurrentCompanyId != null && policy.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingVoucherGapEvidence>()
            .HasQueryFilter(evidence =>
                CurrentCompanyId != null && evidence.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCommerceEventReceipt>()
            .HasQueryFilter(receipt =>
                CurrentCompanyId != null && receipt.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingConfiguration>()
            .HasQueryFilter(configuration =>
                CurrentCompanyId != null && configuration.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingConfigurationAccountRole>()
            .HasQueryFilter(role =>
                CurrentCompanyId != null && role.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingPolicyPackSelection>()
            .HasQueryFilter(selection =>
                CurrentCompanyId != null && selection.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyStatutoryProfile>()
            .HasQueryFilter(profile =>
                CurrentCompanyId != null && profile.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<StatutoryDocumentSeries>()
            .HasQueryFilter(series =>
                CurrentCompanyId != null && series.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<StatutoryDocumentNumberAllocation>()
            .HasQueryFilter(allocation =>
                CurrentCompanyId != null && allocation.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<IssuedStatutoryDocument>()
            .HasQueryFilter(document =>
                CurrentCompanyId != null && document.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingAuthorityPeriod>()
            .HasQueryFilter(period =>
                CurrentCompanyId != null && period.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitch>()
            .HasQueryFilter(providerSwitch =>
                CurrentCompanyId != null && providerSwitch.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchAssessment>()
            .HasQueryFilter(assessment =>
                CurrentCompanyId != null && assessment.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchCapability>()
            .HasQueryFilter(capability =>
                CurrentCompanyId != null && capability.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchDataset>()
            .HasQueryFilter(dataset =>
                CurrentCompanyId != null && dataset.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchGap>()
            .HasQueryFilter(gap =>
                CurrentCompanyId != null && gap.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchStagedRecord>()
            .HasQueryFilter(record =>
                CurrentCompanyId != null && record.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchMappingSet>()
            .HasQueryFilter(mappingSet =>
                CurrentCompanyId != null && mappingSet.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchMappingDecision>()
            .HasQueryFilter(decision =>
                CurrentCompanyId != null && decision.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchMappingRecord>()
            .HasQueryFilter(mappingRecord =>
                CurrentCompanyId != null && mappingRecord.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchRehearsal>()
            .HasQueryFilter(run => CurrentCompanyId != null && run.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchRehearsalInput>()
            .HasQueryFilter(input => CurrentCompanyId != null && input.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchRehearsalDatasetResult>()
            .HasQueryFilter(result => CurrentCompanyId != null && result.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchReconciliationCheck>()
            .HasQueryFilter(check => CurrentCompanyId != null && check.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchManualEvidence>()
            .HasQueryFilter(evidence => CurrentCompanyId != null && evidence.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchCutoverPlan>()
            .HasQueryFilter(plan => CurrentCompanyId != null && plan.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchPlanApproval>()
            .HasQueryFilter(approval => CurrentCompanyId != null && approval.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchPreparation>()
            .HasQueryFilter(preparation => CurrentCompanyId != null && preparation.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchReadinessCheck>()
            .HasQueryFilter(check => CurrentCompanyId != null && check.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchNativeCandidate>()
            .HasQueryFilter(candidate => CurrentCompanyId != null && candidate.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchCandidateValidation>()
            .HasQueryFilter(validation => CurrentCompanyId != null && validation.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchArchiveDependency>()
            .HasQueryFilter(dependency => CurrentCompanyId != null && dependency.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchTargetTransferBatch>()
            .HasQueryFilter(batch => CurrentCompanyId != null && batch.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchTargetTransferItem>()
            .HasQueryFilter(item => CurrentCompanyId != null && item.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchTargetTransferAttempt>()
            .HasQueryFilter(attempt => CurrentCompanyId != null && attempt.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchTargetAcknowledgement>()
            .HasQueryFilter(acknowledgement => CurrentCompanyId != null && acknowledgement.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchCutoverExecution>()
            .HasQueryFilter(execution => CurrentCompanyId != null && execution.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchFinalSnapshot>()
            .HasQueryFilter(snapshot => CurrentCompanyId != null && snapshot.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchFinalCheck>()
            .HasQueryFilter(check => CurrentCompanyId != null && check.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchActivationApproval>()
            .HasQueryFilter(approval => CurrentCompanyId != null && approval.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchNativeMaterialization>()
            .HasQueryFilter(materialization => CurrentCompanyId != null && materialization.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchMonitoringRun>()
            .HasQueryFilter(run => CurrentCompanyId != null && run.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchMonitoringCheck>()
            .HasQueryFilter(check => CurrentCompanyId != null && check.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderSwitchMonitoringIncident>()
            .HasQueryFilter(incident => CurrentCompanyId != null && incident.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingProviderExport>()
            .HasQueryFilter(export =>
                CurrentCompanyId != null && export.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingMigrationRun>()
            .HasQueryFilter(run =>
                CurrentCompanyId != null && run.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingMigrationConflict>()
            .HasQueryFilter(conflict =>
                CurrentCompanyId != null && conflict.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCutoverReport>()
            .HasQueryFilter(report =>
                CurrentCompanyId != null && report.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinancialStatementMapping>()
            .HasQueryFilter(mapping =>
                CurrentCompanyId != null && mapping.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<Budget>()
            .HasQueryFilter(budget =>
                CurrentCompanyId != null && budget.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<Forecast>()
            .HasQueryFilter(forecast =>
                CurrentCompanyId != null && forecast.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<Payment>()
            .HasQueryFilter(payment =>
                CurrentCompanyId != null && payment.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyBankAccount>()
            .HasQueryFilter(bankAccount =>
                CurrentCompanyId != null && bankAccount.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankConnection>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyCurrencyDefinition>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ExchangeRateSource>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ExchangeRateSet>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ExchangeRateObservation>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ExchangeRateEvidence>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ExchangeRateConversion>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ExchangeRateConversionLeg>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ExchangeRateRefreshJob>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CurrencyRevaluationRun>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CurrencyRevaluationPopulationItem>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CurrencyRevaluationRateBinding>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CurrencyRevaluationProposalLine>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CurrencyRevaluationReview>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CurrencyRevaluationReconciliation>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CurrencyRevaluationAccountPolicy>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CurrencyRevaluationSchedule>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankConsentSession>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankConsentVersion>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankConnectionCapabilityGrant>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankDiscoveredAccount>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankAccountMapping>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankConnectionCredential>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankConnectionAuditEvent>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankConsentRevocationTask>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankFeedCheckpoint>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankFeedRawSourceObject>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankFeedSourceTransaction>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankFeedBalanceSnapshot>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankFeedCursorObservation>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankFeedGap>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankTransaction>()
            .HasQueryFilter(bankTransaction =>
                CurrentCompanyId != null && bankTransaction.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankTransactionPaymentLink>()
            .HasQueryFilter(link =>
                CurrentCompanyId != null && link.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankTransactionPostingStateRecord>()
            .HasQueryFilter(state =>
                CurrentCompanyId != null && state.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TreasuryTransfer>()
            .HasQueryFilter(source => CurrentCompanyId != null && source.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankAdjustment>()
            .HasQueryFilter(source => CurrentCompanyId != null && source.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CardSettlement>()
            .HasQueryFilter(source => CurrentCompanyId != null && source.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PayoutSettlement>()
            .HasQueryFilter(source => CurrentCompanyId != null && source.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TreasurySourceEvidence>()
            .HasQueryFilter(evidence => CurrentCompanyId != null && evidence.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TreasurySourceEvent>()
            .HasQueryFilter(auditEvent => CurrentCompanyId != null && auditEvent.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TreasurySourceLedgerLink>()
            .HasQueryFilter(link => CurrentCompanyId != null && link.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PaymentBeneficiaryProfile>()
            .HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PaymentBatch>()
            .HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PaymentBatchObligationLink>()
            .HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PaymentBeneficiarySnapshot>()
            .HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PaymentInstruction>()
            .HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PaymentBatchValidationResult>()
            .HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PaymentBatchValidationIssue>()
            .HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PaymentBatchExportArtifact>()
            .HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PaymentBatchApprovalBinding>()
            .HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PaymentBatchOperation>()
            .HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PaymentCashLedgerLink>()
            .HasQueryFilter(link =>
                CurrentCompanyId != null && link.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BankTransactionCashLedgerLink>()
            .HasQueryFilter(link =>
                CurrentCompanyId != null && link.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PaymentAllocation>()
            .HasQueryFilter(allocation =>
                CurrentCompanyId != null && allocation.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ReconciliationSuggestionRecord>()
            .HasQueryFilter(suggestion =>
                CurrentCompanyId != null && suggestion.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ReconciliationResultRecord>()
            .HasQueryFilter(result =>
                CurrentCompanyId != null && result.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceTransaction>()
            .HasQueryFilter(transaction =>
                CurrentCompanyId != null && transaction.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceInvoice>()
            .HasQueryFilter(invoice =>
                CurrentCompanyId != null && invoice.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceBill>()
            .HasQueryFilter(bill =>
                CurrentCompanyId != null && bill.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAsset>()
            .HasQueryFilter(asset =>
                CurrentCompanyId != null && asset.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FixedAssetClass>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FixedAssetRegisterItem>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FixedAssetComponent>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FixedAssetBookEvent>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FixedAssetMigrationConflict>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FixedAssetDepreciationRun>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FixedAssetDepreciationRunItem>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceBalance>()
            .HasQueryFilter(balance =>
                CurrentCompanyId != null && balance.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceCounterparty>()
            .HasQueryFilter(counterparty =>
                CurrentCompanyId != null && counterparty.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinancePolicyConfiguration>()
            .HasQueryFilter(policy =>
                CurrentCompanyId != null && policy.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceSeedAnomaly>()
            .HasQueryFilter(anomaly =>
                CurrentCompanyId != null && anomaly.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceSimulationStepLog>()
            .HasQueryFilter(log =>
                CurrentCompanyId != null && log.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAgentInsight>()
            .HasQueryFilter(insight =>
                CurrentCompanyId != null && insight.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceWorkflowTriggerExecution>()
            .HasQueryFilter(execution =>
                CurrentCompanyId != null && execution.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceWorkflowTriggerCheckExecution>()
            .HasQueryFilter(execution =>
                CurrentCompanyId != null && execution.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FiscalPeriod>()
            .HasQueryFilter(period =>
                CurrentCompanyId != null && period.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<LedgerEntry>()
            .HasQueryFilter(entry =>
                CurrentCompanyId != null && entry.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<LedgerEntrySourceMapping>()
            .HasQueryFilter(mapping =>
                CurrentCompanyId != null && mapping.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<LedgerEntryLine>()
            .HasQueryFilter(line =>
                CurrentCompanyId != null && line.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<VoucherSeries>()
            .HasQueryFilter(series =>
                CurrentCompanyId != null && series.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<VoucherSequence>()
            .HasQueryFilter(sequence =>
                CurrentCompanyId != null && sequence.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<LedgerPostingIdentity>()
            .HasQueryFilter(identity =>
                CurrentCompanyId != null && identity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ManualJournalDraft>()
            .HasQueryFilter(draft => CurrentCompanyId != null && draft.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ManualJournalDraftLine>()
            .HasQueryFilter(line => CurrentCompanyId != null && line.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ManualJournalEvidenceLink>()
            .HasQueryFilter(link => CurrentCompanyId != null && link.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ManualJournalOperation>()
            .HasQueryFilter(operation => CurrentCompanyId != null && operation.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingSchedule>()
            .HasQueryFilter(schedule => CurrentCompanyId != null && schedule.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingScheduleVersion>()
            .HasQueryFilter(version => CurrentCompanyId != null && version.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingScheduleLine>()
            .HasQueryFilter(line => CurrentCompanyId != null && line.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingScheduleLineDimension>()
            .HasQueryFilter(dimension => CurrentCompanyId != null && dimension.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingScheduleEvidenceLink>()
            .HasQueryFilter(link => CurrentCompanyId != null && link.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingScheduleApprovalBinding>()
            .HasQueryFilter(binding => CurrentCompanyId != null && binding.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingScheduleOccurrence>()
            .HasQueryFilter(occurrence => CurrentCompanyId != null && occurrence.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingScheduleOccurrenceException>()
            .HasQueryFilter(exception => CurrentCompanyId != null && exception.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingScheduleOperation>()
            .HasQueryFilter(operation => CurrentCompanyId != null && operation.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseTemplate>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseTemplateVersion>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseTemplateSection>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseTaskDefinition>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseTaskDefinitionDependency>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseEvidenceRequirement>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseTemplateHistory>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseInstance>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseTask>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseTaskDependency>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseTaskEvidence>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseTaskNote>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseTaskBlocker>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseStatusHistory>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseOperation>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanyAccountingClosePolicy>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseReadinessSnapshot>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseReadinessCheck>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseWaiver>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseReopenRequest>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingCloseSignOff>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceDraft>()
            .HasQueryFilter(draft => CurrentCompanyId != null && draft.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceDraftLine>()
            .HasQueryFilter(line => CurrentCompanyId != null && line.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceDraftEvidenceLink>()
            .HasQueryFilter(link => CurrentCompanyId != null && link.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceDraftOperation>()
            .HasQueryFilter(operation => CurrentCompanyId != null && operation.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceSchedule>()
            .HasQueryFilter(schedule => CurrentCompanyId != null && schedule.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceScheduleLine>()
            .HasQueryFilter(line => CurrentCompanyId != null && line.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceScheduleEvidenceLink>()
            .HasQueryFilter(link => CurrentCompanyId != null && link.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceScheduleOccurrence>()
            .HasQueryFilter(occurrence => CurrentCompanyId != null && occurrence.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceScheduleOperation>()
            .HasQueryFilter(operation => CurrentCompanyId != null && operation.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<LedgerEntryEvidenceLink>()
            .HasQueryFilter(link => CurrentCompanyId != null && link.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceAccountingProfile>()
            .HasQueryFilter(profile => CurrentCompanyId != null && profile.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CustomerInvoiceAccountingLine>()
            .HasQueryFilter(line => CurrentCompanyId != null && line.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupplierBillAccountingProfile>()
            .HasQueryFilter(profile => CurrentCompanyId != null && profile.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupplierBillAccountingLine>()
            .HasQueryFilter(line => CurrentCompanyId != null && line.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TrialBalanceSnapshot>()
            .HasQueryFilter(snapshot =>
                CurrentCompanyId != null && snapshot.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinancialStatementSnapshot>()
            .HasQueryFilter(snapshot =>
                CurrentCompanyId != null && snapshot.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinancialStatementSnapshotLine>()
            .HasQueryFilter(line =>
                CurrentCompanyId != null && line.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinancialReportSuiteSnapshot>()
            .HasQueryFilter(snapshot =>
                CurrentCompanyId != null && snapshot.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ReportDefinition>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ReportDefinitionVersion>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ReportDefinitionSection>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ReportDefinitionLine>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ReportDefinitionAccountGroup>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ReportDefinitionAccountGroupMember>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ReportDefinitionComparison>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ReportDefinitionValidationResult>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ReportDefinitionValidationIssue>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ReportDefinitionApproval>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ReportDefinitionCommandReceipt>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingTaxReview>()
            .HasQueryFilter(review => CurrentCompanyId != null && review.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<VatFilingPeriod>()
            .HasQueryFilter(period => CurrentCompanyId != null && period.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<HmrcSandboxConnection>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<HmrcSandboxSubmission>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<VatReturn>()
            .HasQueryFilter(vatReturn => CurrentCompanyId != null && vatReturn.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<VatReturnBoxResult>()
            .HasQueryFilter(box => CurrentCompanyId != null && box.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<VatReturnSourceContribution>()
            .HasQueryFilter(contribution => CurrentCompanyId != null && contribution.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<VatReturnValidationIssue>()
            .HasQueryFilter(issue => CurrentCompanyId != null && issue.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<VatReturnReview>()
            .HasQueryFilter(review => CurrentCompanyId != null && review.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ComplianceObligationInstance>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ComplianceObligationDefinition>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ComplianceObligationHistory>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ComplianceSubmissionEvidence>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ComplianceAuthorityAcknowledgement>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ComplianceReminder>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ComplianceCommandReceipt>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AuditPackage>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AuditPackageApproval>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AuditPackageArtifact>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AuditPackageGenerationAttempt>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AuditPackageDownloadAuthorization>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AuditPackageVerificationResult>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountantCompanyGrant>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountantReviewEngagement>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountantReviewItem>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountantEvidenceRequest>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountantEvidenceResponse>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountantEngagementSignOff>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountantReviewHistory>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<YearEndRun>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<YearEndReadinessSnapshot>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<YearEndRetainedEarningsProposal>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<YearEndOpeningBalanceCandidate>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<YearEndApprovalSignOff>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<YearEndSubsequentEvent>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<YearEndCorrectionRecord>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<YearEndHistory>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<YearEndOperation>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingPeriodHistory>()
            .HasQueryFilter(history => CurrentCompanyId != null && history.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingExportJob>()
            .HasQueryFilter(job => CurrentCompanyId != null && job.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MailboxConnection>()
            .HasQueryFilter(connection =>
                CurrentCompanyId != null && connection.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MailboxFolderSyncCursor>()
            .HasQueryFilter(cursor =>
                CurrentCompanyId != null && cursor.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MailboxOAuthAuthorizationState>()
            .HasQueryFilter(state =>
                CurrentCompanyId != null && state.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FortnoxConnection>()
            .HasQueryFilter(connection =>
                CurrentCompanyId != null && connection.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FortnoxOAuthState>()
            .HasQueryFilter(state =>
                CurrentCompanyId != null && state.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FortnoxSyncHistory>()
            .HasQueryFilter(history =>
                CurrentCompanyId != null && history.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FortnoxExternalReference>()
            .HasQueryFilter(reference =>
                CurrentCompanyId != null && reference.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<EmailIngestionRun>()
            .HasQueryFilter(run =>
                CurrentCompanyId != null && run.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<EmailMessageSnapshot>()
            .HasQueryFilter(snapshot =>
                CurrentCompanyId != null && snapshot.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<EmailAttachmentSnapshot>()
            .HasQueryFilter(snapshot =>
                CurrentCompanyId != null && snapshot.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BillDuplicateCheck>()
            .HasQueryFilter(check =>
                CurrentCompanyId != null && check.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<NormalizedBillExtraction>()
            .HasQueryFilter(extraction =>
                CurrentCompanyId != null && extraction.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<DetectedBill>()
            .HasQueryFilter(bill =>
                CurrentCompanyId != null && bill.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<DetectedBillField>()
            .HasQueryFilter(field =>
                CurrentCompanyId != null && field.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceBillReviewState>()
            .HasQueryFilter(state =>
                CurrentCompanyId != null && state.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceBillReviewAction>()
            .HasQueryFilter(action =>
                CurrentCompanyId != null && action.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<BillApprovalProposal>()
            .HasQueryFilter(proposal =>
                CurrentCompanyId != null && proposal.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupplierInvoicePaymentProposal>()
            .HasQueryFilter(proposal =>
                CurrentCompanyId != null && proposal.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupplierInvoiceSourceDocumentAttachment>()
            .HasQueryFilter(attachment =>
                CurrentCompanyId != null && attachment.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupplierInvoiceDraftAction>()
            .HasQueryFilter(action =>
                CurrentCompanyId != null && action.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupplierInvoiceCorrectionAction>()
            .HasQueryFilter(action =>
                CurrentCompanyId != null && action.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupplierInvoiceEnrichmentAction>()
            .HasQueryFilter(action =>
                CurrentCompanyId != null && action.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanySimulationRunHistory>()
            .HasQueryFilter(history =>
                CurrentCompanyId != null && history.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanySimulationState>()
            .HasQueryFilter(state =>
                CurrentCompanyId != null && state.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanySimulationRunTransition>()
            .HasQueryFilter(transition =>
                CurrentCompanyId != null && transition.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CompanySimulationRunDayLog>()
            .HasQueryFilter(log =>
                CurrentCompanyId != null && log.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SimulationCashDeltaRecord>()
            .HasQueryFilter(record =>
                CurrentCompanyId != null && record.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SimulationEventRecord>()
            .HasQueryFilter(record =>
                CurrentCompanyId != null && record.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceIntegrationConnection>()
            .HasQueryFilter(connection =>
                CurrentCompanyId != null && connection.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceIntegrationToken>()
            .HasQueryFilter(token =>
                CurrentCompanyId != null && token.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceIntegrationSyncState>()
            .HasQueryFilter(state =>
                CurrentCompanyId != null && state.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceExternalReference>()
            .HasQueryFilter(reference =>
                CurrentCompanyId != null && reference.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceIntegrationAuditEvent>()
            .HasQueryFilter(auditEvent =>
                CurrentCompanyId != null && auditEvent.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceIntegrationWriteCommandRecord>()
            .HasQueryFilter(command =>
                CurrentCompanyId != null && command.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesPipelineStage>()
            .HasQueryFilter(stage =>
                !stage.IsDeleted &&
                (stage.CompanyId == SalesPipelineStage.SystemCompanyId ||
                 (CurrentCompanyId != null && stage.CompanyId == CurrentCompanyId)));
        modelBuilder.Entity<Lead>()
            .HasQueryFilter(lead =>
                CurrentCompanyId != null && lead.CompanyId == CurrentCompanyId && !lead.IsDeleted);
        modelBuilder.Entity<Deal>()
            .HasQueryFilter(deal =>
                CurrentCompanyId != null && deal.CompanyId == CurrentCompanyId && !deal.IsDeleted);
        modelBuilder.Entity<Contact>()
            .HasQueryFilter(contact =>
                CurrentCompanyId != null && contact.CompanyId == CurrentCompanyId && !contact.IsDeleted);
        modelBuilder.Entity<CustomerCompany>()
            .HasQueryFilter(customer =>
                CurrentCompanyId != null && customer.CompanyId == CurrentCompanyId && !customer.IsDeleted);
        modelBuilder.Entity<SalesActivity>()
            .HasQueryFilter(activity =>
                CurrentCompanyId != null && activity.CompanyId == CurrentCompanyId && !activity.IsDeleted);
        modelBuilder.Entity<SalesAgentRecommendation>()
            .HasQueryFilter(recommendation =>
                CurrentCompanyId != null && recommendation.CompanyId == CurrentCompanyId && !recommendation.IsDeleted);
        modelBuilder.Entity<SalesSequence>()
            .HasQueryFilter(sequence =>
                CurrentCompanyId != null && sequence.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesSequenceStep>()
            .HasQueryFilter(step =>
                CurrentCompanyId != null && step.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesCampaign>()
            .HasQueryFilter(campaign =>
                CurrentCompanyId != null && campaign.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesCampaignContact>()
            .HasQueryFilter(contact =>
                CurrentCompanyId != null && contact.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesCampaignObjective>()
            .HasQueryFilter(objective =>
                CurrentCompanyId != null && objective.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesCampaignOffer>()
            .HasQueryFilter(offer =>
                CurrentCompanyId != null && offer.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesCampaignAudienceSegment>()
            .HasQueryFilter(segment =>
                CurrentCompanyId != null && segment.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesCampaignAudienceSnapshot>()
            .HasQueryFilter(snapshot =>
                CurrentCompanyId != null && snapshot.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesCampaignAudienceMember>()
            .HasQueryFilter(member =>
                CurrentCompanyId != null && member.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesCampaignMilestone>()
            .HasQueryFilter(milestone =>
                CurrentCompanyId != null && milestone.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesCampaignActivity>()
            .HasQueryFilter(activity =>
                CurrentCompanyId != null && activity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesCampaignKpiDefinition>()
            .HasQueryFilter(definition =>
                CurrentCompanyId != null && definition.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesCampaignKpiSnapshot>()
            .HasQueryFilter(snapshot =>
                CurrentCompanyId != null && snapshot.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesCampaignCost>()
            .HasQueryFilter(cost =>
                CurrentCompanyId != null && cost.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesSequenceExecution>()
            .HasQueryFilter(execution =>
                CurrentCompanyId != null && execution.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesSequenceExecutionStep>()
            .HasQueryFilter(step =>
                CurrentCompanyId != null && step.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesAutomationPolicy>()
            .HasQueryFilter(policy =>
                CurrentCompanyId != null && policy.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesActionApproval>()
            .HasQueryFilter(approval =>
                CurrentCompanyId != null && approval.CompanyId == CurrentCompanyId && !approval.IsDeleted);
        modelBuilder.Entity<SalesEmailLink>()
            .HasQueryFilter(link =>
                CurrentCompanyId != null && link.CompanyId == CurrentCompanyId && !link.IsDeleted);
        modelBuilder.Entity<OutboundMessageReview>()
            .HasQueryFilter(review =>
                CurrentCompanyId != null && review.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesMessagePerformance>()
            .HasQueryFilter(performance =>
                CurrentCompanyId != null && performance.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<WebsiteLeadSubmission>()
            .HasQueryFilter(submission =>
                CurrentCompanyId != null && submission.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<RevenueForecastSnapshot>()
            .HasQueryFilter(snapshot =>
                CurrentCompanyId != null && snapshot.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<DealRiskScoreSnapshot>()
            .HasQueryFilter(snapshot =>
                CurrentCompanyId != null && snapshot.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesFinanceHandoff>()
            .HasQueryFilter(handoff =>
                CurrentCompanyId != null &&
                handoff.CompanyId == CurrentCompanyId &&
                !handoff.Deal.IsDeleted);
        modelBuilder.Entity<MarketingObjective>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingPlan>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingPlanObjective>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingVideoPackage>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingVideoPackageExport>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingVideoProduction>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingContentBrief>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingContentVariant>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingSalesHandoff>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingChannelObservation>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingExperiment>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingQualificationDefinition>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingQualificationEvaluation>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingQualificationFeedback>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingSegmentSizeEstimate>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingSegmentEconomicEstimate>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingSegmentScorePolicy>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingSegmentScoreDimension>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingSegmentTargetDecision>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingSegmentArtifactMapping>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingJourneyInboundEvent>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingJourneyStepAttempt>()
            .HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingAttributionTouch>().HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingAttributionModelDefinition>().HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingAttributionAllocation>().HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingExperimentExposure>().HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingExperimentDecisionRecord>().HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingSegmentLearningProposal>().HasQueryFilter(entity => CurrentCompanyId != null && entity.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportCase>()
            .HasQueryFilter(supportCase =>
                CurrentCompanyId != null && supportCase.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportDiscordConnection>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportDiscordInstallation>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportDiscordTicket>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportDiscordDelivery>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportDiscordInboxEvent>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportMessage>()
            .HasQueryFilter(message =>
                CurrentCompanyId != null && message.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportCaseEvent>()
            .HasQueryFilter(supportEvent =>
                CurrentCompanyId != null && supportEvent.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportCaseAssignment>()
            .HasQueryFilter(assignment =>
                CurrentCompanyId != null && assignment.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportSlaPolicy>()
            .HasQueryFilter(policy =>
                CurrentCompanyId != null && policy.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportCaseResolution>()
            .HasQueryFilter(resolution =>
                CurrentCompanyId != null && resolution.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportReplyDraft>()
            .HasQueryFilter(draft =>
                CurrentCompanyId != null && draft.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportRefundRequest>()
            .HasQueryFilter(refund =>
                CurrentCompanyId != null && refund.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportKnowledgeGap>()
            .HasQueryFilter(gap =>
                CurrentCompanyId != null && gap.CompanyId == CurrentCompanyId);

        modelBuilder.Entity<AccountingDimensionType>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingDimensionMember>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingDimensionAccountPolicy>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingDimensionCombinationRule>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingDimensionExternalMapping>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingDimensionMappingConflict>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingAllocationTemplate>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingAllocationTemplateVersion>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingAllocationTemplateLine>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingAllocationApplication>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingAllocationApplicationLine>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AccountingAllocationEvidenceLink>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<LedgerEntryLineDimension>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<ManualJournalDraftLineDimension>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CollaborationContribution>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CollaborationExecutionLease>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<CollaborationArtifactHandoff>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceConversationRun>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceConversationRunStep>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceConversationRunRevision>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceConversationRunAttempt>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAutonomyGrant>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAutonomyGrantVersion>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceAutonomyControl>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesCapacityProposalRevision>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MonthlyReviewSnapshot>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportCapacityProposalRevision>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SupportIssueGroupingRevision>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<MarketingBudgetProposalRevision>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceForecastRevision>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<FinanceVarianceExplanation>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TaskTypePolicy>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AgentExecutionControl>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AgentExecutionControlCommand>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<AgentExecutionAdmission>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<TaskTypePolicyRevision>().HasQueryFilter(x => CurrentCompanyId != null && x.CompanyId == CurrentCompanyId);

    }

    private void ApplySqliteCompatibilityMappings(ModelBuilder modelBuilder)
    {
        if (!string.Equals(Database.ProviderName, "Microsoft.EntityFrameworkCore.Sqlite", StringComparison.Ordinal))
        {
            return;
        }

        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(entity => entity.GetProperties()))
        {
            if (string.Equals(property.GetColumnType(), "nvarchar(max)", StringComparison.OrdinalIgnoreCase))
            {
                property.SetColumnType("TEXT");
            }

            if (string.Equals(property.GetColumnType(), "varbinary(max)", StringComparison.OrdinalIgnoreCase))
            {
                property.SetColumnType("BLOB");
            }

            var defaultValueSql = property.GetDefaultValueSql();
            if (defaultValueSql?.StartsWith("N'", StringComparison.OrdinalIgnoreCase) == true)
            {
                property.SetDefaultValueSql(defaultValueSql[1..]);
            }
        }

        modelBuilder.Entity<CompanyResponsibilityAssignment>()
            .HasIndex(x => new { x.CompanyId, x.ResponsibilityArea })
            .HasFilter("\"assignment_kind\" = 'primary'");

        modelBuilder.Entity<VoucherSequence>().Property(sequence => sequence.RowVersion)
            .HasColumnType("BLOB")
            .ValueGeneratedNever()
            .IsConcurrencyToken();
        modelBuilder.Entity<LedgerEntry>().Property(entry => entry.RowVersion)
            .HasColumnType("BLOB")
            .ValueGeneratedNever()
            .IsConcurrencyToken();
        modelBuilder.Entity<FiscalPeriod>().Property(period => period.RowVersion)
            .HasColumnType("BLOB")
            .ValueGeneratedNever()
            .IsConcurrencyToken();
        modelBuilder.Entity<AccountingExportJob>().Property(job => job.RowVersion)
            .HasColumnType("BLOB")
            .ValueGeneratedNever()
            .IsConcurrencyToken();
        modelBuilder.Entity<VatReturn>().Property(vatReturn => vatReturn.RowVersion)
            .HasColumnType("BLOB")
            .ValueGeneratedNever()
            .IsConcurrencyToken();

        modelBuilder.Entity<DealIntelligenceSignal>().ToTable(table =>
            table.HasCheckConstraint(
                "CK_deal_intelligence_signals_explanation_required",
                "LENGTH(TRIM(explanation)) > 0"));

    }
}
