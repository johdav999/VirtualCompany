using VirtualCompany.Application.Approvals;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Application.CustomerMemory;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Activity;
using VirtualCompany.Application.BackgroundExecution;
using VirtualCompany.Application.Alerts;
using VirtualCompany.Application.Cockpit;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Briefings;
using VirtualCompany.Application.Context;
using VirtualCompany.Application.Chat;
using VirtualCompany.Application.GuidedWork;
using StackExchange.Redis;
using VirtualCompany.Application.Focus;
using VirtualCompany.Application.ExecutionExceptions;
using VirtualCompany.Application.Escalations;
using VirtualCompany.Application.Orchestration;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Insights;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Tasks;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Memory;
using VirtualCompany.Application.Workflows;
using VirtualCompany.Application.Sales;
using VirtualCompany.Application.Support;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Communication;
using VirtualCompany.Application.Mobile;
using VirtualCompany.Application.Notifications;
using VirtualCompany.Application.ProactiveMessaging;
using VirtualCompany.Infrastructure.Security;
using VirtualCompany.Domain.Events;
using VirtualCompany.Infrastructure.Activity;
using VirtualCompany.Infrastructure.Auditing;
using VirtualCompany.Infrastructure.BackgroundJobs;
using VirtualCompany.Infrastructure.Auth;
using VirtualCompany.Infrastructure.Authorization;
using VirtualCompany.Infrastructure.Context;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Infrastructure.Communication;
using VirtualCompany.Infrastructure.Documents;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Memory;
using VirtualCompany.Infrastructure.Observability;
using VirtualCompany.Infrastructure.Tenancy;

namespace VirtualCompany.Infrastructure.Companies;

public static class OperationsModuleRegistration
{
    public static IServiceCollection AddOperationsInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<VirtualCompany.Infrastructure.Operations.Reporting.ReportingService>();
        services.AddScoped<VirtualCompany.Application.Reporting.IReportingService>(provider =>
            provider.GetRequiredService<VirtualCompany.Infrastructure.Operations.Reporting.ReportingService>());
        services.AddScoped<VirtualCompany.Application.Reporting.IReportRenderer, VirtualCompany.Infrastructure.Operations.Reporting.ReportCsvRenderer>();
        services.AddScoped<VirtualCompany.Application.Reporting.IReportRenderer, VirtualCompany.Infrastructure.Operations.Reporting.ReportJsonRenderer>();
        services.AddScoped<VirtualCompany.Application.Reporting.IReportRenderer, VirtualCompany.Infrastructure.Operations.Reporting.ReportXlsxRenderer>();
        services.AddScoped<VirtualCompany.Application.Reporting.IReportRenderer, VirtualCompany.Infrastructure.Operations.Reporting.ReportPdfRenderer>();
        services.AddSingleton<VirtualCompany.Application.Reporting.IChartImageRenderer, VirtualCompany.Infrastructure.Operations.Reporting.EChartsImageRenderer>();
        services.AddScoped<VirtualCompany.Infrastructure.Operations.Reporting.FinanceReportingAgentReadService>();
        services.AddScoped<VirtualCompany.Application.Reporting.IReportCompletionHandler, VirtualCompany.Infrastructure.Operations.Reporting.FinanceLiquidityReportMonitor>();
        services.AddScoped<VirtualCompany.Application.Reporting.IReportMonitorGrantReader, VirtualCompany.Infrastructure.Operations.Reporting.FinanceLiquidityReportMonitor>();
        services.AddOptions<VirtualCompany.Infrastructure.Operations.Reporting.ReportingWorkerOptions>().Bind(configuration.GetSection("Reporting:Worker"));
        services.AddHostedService<VirtualCompany.Infrastructure.Operations.Reporting.ReportingBackgroundService>();
        services.AddScoped<ICommunicationLanguageService, CommunicationLanguageService>();

        services.AddOptions<CompanyDocumentOptions>()
            .Bind(configuration.GetSection(CompanyDocumentOptions.SectionName));

        services.AddOptions<MicrosoftGraphDocumentRepositoryOptions>()
            .Bind(configuration.GetSection(MicrosoftGraphDocumentRepositoryOptions.SectionName))
            .Validate(options =>
            {
                if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                {
                    return false;
                }

                return uri.Host.Equals("graph.microsoft.com", StringComparison.OrdinalIgnoreCase) ||
                    uri.Host.Equals("graph.microsoft.us", StringComparison.OrdinalIgnoreCase) ||
                    uri.Host.Equals("dod-graph.microsoft.us", StringComparison.OrdinalIgnoreCase) ||
                    uri.Host.Equals("microsoftgraph.chinacloudapi.cn", StringComparison.OrdinalIgnoreCase);
            }, "Microsoft Graph document repository BaseUrl must use HTTPS and an approved Microsoft Graph cloud host.")
            .Validate(options => options.RequestTimeoutSeconds is >= 5 and <= 120 &&
                options.MaxProviderPagesPerBrowse is >= 1 and <= 100 &&
                options.MaxAncestryDepth is >= 1 and <= 1024,
                "Microsoft Graph document repository limits are invalid.")
            .ValidateOnStart();
        services.AddHttpClient(MicrosoftGraphDocumentRepositoryAdapter.ClientName, (provider, client) =>
        {
            var options = provider.GetRequiredService<IOptions<MicrosoftGraphDocumentRepositoryOptions>>().Value;
            client.BaseAddress = new Uri(options.BaseUrl.EndsWith('/') ? options.BaseUrl : options.BaseUrl + "/");
            client.Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
        }).ConfigurePrimaryHttpMessageHandler(static () => new HttpClientHandler
        {
            AllowAutoRedirect = false
        });
        services.AddHttpClient(MicrosoftGraphDocumentRepositorySetupAdapter.ClientName, (provider, client) =>
        {
            var options = provider.GetRequiredService<IOptions<MicrosoftGraphDocumentRepositoryOptions>>().Value;
            client.BaseAddress = new Uri(options.BaseUrl.EndsWith('/') ? options.BaseUrl : options.BaseUrl + "/");
            client.Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
        }).ConfigurePrimaryHttpMessageHandler(static () => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHttpClient(MicrosoftGraphDocumentRepositoryPermissionAdapter.ClientName, (provider, client) =>
        {
            var options = provider.GetRequiredService<IOptions<MicrosoftGraphDocumentRepositoryOptions>>().Value;
            client.BaseAddress = new Uri(options.BaseUrl.EndsWith('/') ? options.BaseUrl : options.BaseUrl + "/");
            client.Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
        }).ConfigurePrimaryHttpMessageHandler(static () => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddOptions<Microsoft365DocumentOnboardingOptions>()
            .Bind(configuration.GetSection(Microsoft365DocumentOnboardingOptions.SectionName));
        services.AddHostedService<Microsoft365DocumentOnboardingDevelopmentSecretBootstrapper>();
        services.AddHttpClient(DocumentRepositoryMicrosoftOnboardingService.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        }).ConfigurePrimaryHttpMessageHandler(static () => new HttpClientHandler { AllowAutoRedirect = false });

        services.AddOptions<CompanyOutboxDispatcherOptions>()
            .Bind(configuration.GetSection(CompanyOutboxDispatcherOptions.SectionName));

        services.AddOptions<KnowledgeChunkingOptions>()
            .Bind(configuration.GetSection(KnowledgeChunkingOptions.SectionName));

        services.AddOptions<KnowledgeEmbeddingOptions>()
            .Bind(configuration.GetSection(KnowledgeEmbeddingOptions.SectionName));

        services.AddOptions<KnowledgeIndexingOptions>()
            .Bind(configuration.GetSection(KnowledgeIndexingOptions.SectionName));

        services.AddOptions<CompanyDocumentVirusScannerOptions>()
            .Bind(configuration.GetSection(CompanyDocumentVirusScannerOptions.SectionName));
        services.AddOptions<DocumentRepositoryImportOptions>()
            .Bind(configuration.GetSection(DocumentRepositoryImportOptions.SectionName));
        services.AddOptions<DocumentRepositorySynchronizationOptions>()
            .Bind(configuration.GetSection(DocumentRepositorySynchronizationOptions.SectionName));
        services.AddOptions<DocumentRepositoryOperationsOptions>()
            .Bind(configuration.GetSection(DocumentRepositoryOperationsOptions.SectionName))
            .Validate(options => options.CleanupIntervalMinutes >= 1 && options.AbandonedStagedArtifactDays >= 1 &&
                options.TerminalArtifactDays >= 1 && options.SupersededChunkDays >= 1 &&
                options.CleanupBatchSize is >= 1 and <= 1000,
                "Document repository operations retention settings are outside supported bounds.")
            .ValidateOnStart();

        services.AddOptions<GroundedContextRetrievalCacheOptions>()
            .Bind(configuration.GetSection(GroundedContextRetrievalCacheOptions.SectionName));

        services.AddOptions<ProactiveTaskCreationOptions>()
            .Bind(configuration.GetSection(ProactiveTaskCreationOptions.SectionName))
            .PostConfigure(options =>
                options.DeduplicationWindowSeconds = Math.Max(1, options.DeduplicationWindowSeconds));

        services.AddOptions<ExecutiveCockpitDashboardCacheOptions>()
            .Bind(configuration.GetSection(ExecutiveCockpitDashboardCacheOptions.SectionName))
            .Validate(options => options.TtlSeconds > 0 && options.WidgetTtlSeconds > 0, "Executive cockpit cache TTL values must be positive.")
            .PostConfigure(options =>
            {
                options.KeyPrefix = string.IsNullOrWhiteSpace(options.KeyPrefix)
                    ? "vc:executive-cockpit"
                    : options.KeyPrefix.Trim().TrimEnd(':');
                options.KeyVersion = string.IsNullOrWhiteSpace(options.KeyVersion)
                    ? "v1"
                    : options.KeyVersion.Trim().ToLowerInvariant();
            });
        services.AddOptions<CompanyDashboardBriefingSummaryService.DashboardBriefingSummaryOptions>()
            .Bind(configuration.GetSection(CompanyDashboardBriefingSummaryService.DashboardBriefingSummaryOptions.SectionName));
        services.AddOptions<AgentBriefDraftOptions>()
            .Bind(configuration.GetSection(AgentBriefDraftOptions.SectionName))
            .PostConfigure(options =>
            {
                if (string.IsNullOrWhiteSpace(options.ApiKey))
                {
                    options.ApiKey = configuration["OPENAI_API_KEY"] ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? string.Empty;
                }
            });
        services.AddHttpClient(OpenAiAgentBriefDraftService.ClientName);
        services.AddOptions<GuidedDialogueOptions>()
            .Bind(configuration.GetSection(GuidedDialogueOptions.SectionName))
            .Validate(options => Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps,
                "GuidedDialogue:BaseUrl must be an absolute HTTPS URL.")
            .Validate(options => !options.Enabled || (!string.IsNullOrWhiteSpace(options.Model) && options.TimeoutSeconds is >= 5 and <= 120 &&
                options.MaxOutputTokens is >= 128 and <= 16_384 && options.ReviewTokenMinutes is >= 5 and <= 60 &&
                options.RetentionDays is >= 1 and <= 3_650 && options.MaxTurnCharacters is >= 100 and <= 16_000 &&
                options.MaxActiveSessionsPerUser is >= 1 and <= 100 && options.MaxFieldsPerArtifact is >= 1 and <= 200),
                "Enabled GuidedDialogue text limits or model configuration are invalid.")
            .Validate(options => !options.RealtimeEnabled || (!string.IsNullOrWhiteSpace(options.RealtimeModel) &&
                !string.IsNullOrWhiteSpace(options.RealtimeVoice) && !string.IsNullOrWhiteSpace(options.RealtimeTranscriptionModel) &&
                options.MaxVoiceMinutes is >= 1 and <= 120 && options.MaxVoiceReconnects is >= 0 and <= 5 &&
                options.MaxActiveVoiceCallsPerUser is >= 1 and <= 5),
                "GuidedDialogue Realtime limits or model configuration are invalid.")
            .Validate(options => !options.ResearchEnabled || (!string.IsNullOrWhiteSpace(options.ResearchModel) &&
                options.ResearchMaxOutputTokens is >= 300 and <= 3000),
                "GuidedDialogue research limits or model configuration are invalid.")
            .ValidateOnStart();
        services.AddHttpClient(OpenAiGuidedCheckpointProvider.ClientName);
        services.AddHttpClient(GuidedRealtimeCallService.ClientName, client => client.BaseAddress = new Uri("https://api.openai.com/v1/"));
        services.AddHttpClient(OpenAiGuidedEvidenceResearchService.ClientName);
        services.AddHealthChecks().AddCheck<GuidedDialogueHealthCheck>("guided-dialogue", tags: ["ready"]);
        services.AddSingleton<GuidedRealtimeSidebandRegistry>();
        services.AddHostedService<GuidedRealtimeRecoveryWorker>();
        services.AddOptions<SharedAgentAiOptions>()
            .Bind(configuration.GetSection(SharedAgentAiOptions.SectionName))
            .PostConfigure(options =>
            {
                if (string.IsNullOrWhiteSpace(options.ApiKey))
                {
                    options.ApiKey = configuration["OPENAI_API_KEY"] ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? string.Empty;
                }
            });
        services.AddOptions<SharedRealtimeAgentOptions>()
            .Bind(configuration.GetSection(SharedRealtimeAgentOptions.SectionName))
            .PostConfigure(options =>
            {
                if (string.IsNullOrWhiteSpace(options.ApiKey))
                    options.ApiKey = configuration["OPENAI_API_KEY"] ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? string.Empty;
            })
            .Validate(options => Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
                                 (!options.Enabled || (!string.IsNullOrWhiteSpace(options.Model) && !string.IsNullOrWhiteSpace(options.Voice) &&
                                  !string.IsNullOrWhiteSpace(options.TranscriptionModel) && options.TimeoutSeconds is >= 5 and <= 60 &&
                                  options.ClientSecretTtlSeconds is >= 30 and <= 600)),
                "Shared Realtime Agent configuration is outside supported safety boundaries.")
            .ValidateOnStart();
        services.AddOptions<FinanceToolPlannerOptions>()
            .Bind(configuration.GetSection(FinanceToolPlannerOptions.SectionName))
            .Validate(options =>
                options.MaximumSteps is >= 1 and <= 25 &&
                options.MaximumRecords is >= 1 and <= 50 &&
                options.MaximumInputCharacters is >= 4_000 and <= 100_000 &&
                options.MaximumOutputCharacters is >= 4_000 and <= 64_000 &&
                options.MaximumModelCalls == 1 &&
                options.MaximumToolCalls is >= 1 and <= 25 &&
                options.MaximumToolCalls >= options.MaximumSteps &&
                options.MaximumElapsedSeconds is >= 5 and <= 120 &&
                options.MaximumEstimatedCost is >= 0 and <= 1_000,
                "Finance tool planner limits are outside supported safety boundaries.")
            .ValidateOnStart();
        services.AddOptions<FinanceConversationExecutionOptions>()
            .Bind(configuration.GetSection(FinanceConversationExecutionOptions.SectionName))
            .Validate(options =>
                options.MaximumElapsedSeconds is >= 5 and <= 120 &&
                options.MaximumReadAttempts is >= 1 and <= 3 &&
                options.MaximumPlanRevisions is >= 1 and <= 3 &&
                options.MaximumValidatedOutputCharacters is >= 4_000 and <= 64_000,
                "Finance conversational execution limits are outside supported safety boundaries.")
            .ValidateOnStart();
        services.AddOptions<FinanceMutationHandoffOptions>()
            .Bind(configuration.GetSection(FinanceMutationHandoffOptions.SectionName))
            .Validate(options => options.ConfirmationLifetimeSeconds is >= 30 and <= 900,
                "Finance mutation confirmation lifetime must be between 30 and 900 seconds.")
            .ValidateOnStart();
        services.AddOptions<FinanceConversationRunOptions>()
            .Bind(configuration.GetSection(FinanceConversationRunOptions.SectionName))
            .Validate(options => options.BatchSize is >= 1 and <= 25 &&
                                 options.PollIntervalSeconds is >= 2 and <= 300 &&
                                 options.LeaseSeconds is >= 15 and <= 300 &&
                                 options.ConfirmationLifetimeSeconds is >= 30 and <= 900 &&
                                 options.RetentionDays is >= 7 and <= 365,
                "Durable Finance conversation run options are outside supported safety boundaries.")
            .ValidateOnStart();
        services.AddHttpClient(SharedAgentReasoningGateway.ClientName);
        services.AddHttpClient(OpenAiRealtimeAgentSessionGateway.ClientName);
        services.AddSingleton<OpenAiRealtimeAgentSessionGateway>();
        services.AddSingleton<IApprovedSpeechGateway, ApprovedSpeechGateway>();
        services.AddSingleton<IRealtimeAgentSessionGateway>(provider =>
            provider.GetRequiredService<OpenAiRealtimeAgentSessionGateway>());
        services.AddSingleton<IRealtimeAgentPcmSessionGateway>(provider =>
            provider.GetRequiredService<OpenAiRealtimeAgentSessionGateway>());
        services.AddSingleton<IRealtimeAgentConversationGateway>(provider =>
            provider.GetRequiredService<OpenAiRealtimeAgentSessionGateway>());
        services.AddHealthChecks().AddCheck<RealtimeAgentGatewayHealthCheck>("shared-realtime-agent", tags: ["ready"]);
        services.AddOptions<AgentMemoryCandidateExpiryOptions>()
            .Bind(configuration.GetSection(AgentMemoryCandidateExpiryOptions.SectionName));


        services.AddOptions<MultiAgentCollaborationOptions>()
            .Bind(configuration.GetSection(MultiAgentCollaborationOptions.SectionName))
            .PostConfigure(options =>
            {
                options.MaxWorkers = options.MaxWorkers > 0 ? options.MaxWorkers : 3;
                options.MaxDepth = 1;
                options.MaxRuntimeSeconds = options.MaxRuntimeSeconds > 0 ? options.MaxRuntimeSeconds : 45;
                options.MaxTotalSteps = options.MaxTotalSteps > 0 ? options.MaxTotalSteps : 6;
            });

        services.AddSingleton<GroundedContextRetrievalCacheKeyBuilder>();
        services.AddSingleton<IGroundedContextRetrievalSectionCache, GroundedContextRetrievalSectionCache>();
        services.AddSingleton<ExecutiveCockpitCacheKeyBuilder>();
        services.AddHttpClient(OpenAiCompatibleEmbeddingGenerator.ClientName);
        services.AddHttpClient(CompanyDashboardBriefingSummaryService.ClientName);
        services.AddHostedService<CompanyOutboxDispatcherBackgroundService>();
        services.AddHostedService<FinanceConversationRunBackgroundService>();
        services.AddOptions<WorkflowSchedulerOptions>()
            .Bind(configuration.GetSection(WorkflowSchedulerOptions.SectionName));
        services.AddOptions<WorkflowProgressionOptions>()
            .Bind(configuration.GetSection(WorkflowProgressionOptions.SectionName));
        services.AddOptions<AgentScheduledTriggerSchedulerOptions>()
            .Bind(configuration.GetSection(AgentScheduledTriggerSchedulerOptions.SectionName));
        services.AddOptions<TriggerWorkerOptions>()
            .Bind(configuration.GetSection(TriggerWorkerOptions.SectionName));
        services.AddScoped<IWorkflowSchedulerCoordinator, WorkflowSchedulerCoordinator>();
        services.AddHostedService<WorkflowSchedulerBackgroundService>();
        services.AddScoped<IWorkflowProgressionCoordinator, WorkflowProgressionCoordinator>();
        services.AddScoped<IWorkflowProgressionService, WorkflowProgressionService>();
        services.AddOptions<BriefingSchedulerOptions>().Bind(configuration.GetSection(BriefingSchedulerOptions.SectionName));
        services.AddOptions<BriefingUpdateJobWorkerOptions>().Bind(configuration.GetSection(BriefingUpdateJobWorkerOptions.SectionName));
        services.AddScoped<BriefingSchedulerCoordinator>();
        services.AddHostedService<BriefingSchedulerBackgroundService>();
        services.AddOptions<RoleAgentCadenceOptions>().Bind(configuration.GetSection(RoleAgentCadenceOptions.SectionName));
        services.AddHostedService<RoleAgentCadenceBackgroundService>();
        services.AddOptions<FinanceAutonomyTriggerOptions>().Bind(configuration.GetSection(FinanceAutonomyTriggerOptions.SectionName));
        services.AddHostedService<FinanceAutonomyTriggerBackgroundService>();
        services.AddOptions<FinanceAutonomyExecutorOptions>()
            .Bind(configuration.GetSection(FinanceAutonomyExecutorOptions.SectionName))
            .Validate(options => options.PollIntervalSeconds is >= 2 and <= 3600 && options.BatchSize is >= 1 and <= 100,
                "Finance autonomy executor options are outside supported safety boundaries.")
            .ValidateOnStart();
        services.AddHostedService<FinanceAutonomyExecutorBackgroundService>();
        services.AddOptions<FinanceAutonomyApprovalOptions>()
            .Bind(configuration.GetSection(FinanceAutonomyApprovalOptions.SectionName))
            .Validate(options => options.PollIntervalSeconds is >= 2 and <= 3600 && options.BatchSize is >= 1 and <= 100,
                "Finance autonomy approval options are outside supported safety boundaries.")
            .ValidateOnStart();
        services.AddHostedService<FinanceAutonomyApprovalBackgroundService>();
        services.AddHostedService<BriefingUpdateJobBackgroundService>();
        services.AddHostedService<WorkflowProgressionBackgroundService>();
        services.AddHostedService<TriggerEvaluationBackgroundService>();

        services.AddScoped<CompanyQueryService>();
        services.AddScoped<ICompanyOutboxEnqueuer, CompanyOutboxEnqueuer>();
        services.AddScoped<ICompanyOutboxProcessor, CompanyOutboxProcessor>();
        services.AddScoped<ISignalEngine, CompanySignalEngine>();
        services.AddScoped<ICompanyInvitationDeliveryDispatcher, CompanyInvitationDeliveryDispatcher>();
        services.AddScoped<ICompanyNotificationDispatcher, CompanyNotificationDispatcher>();
        services.AddScoped<ICompanyInvitationSender, LoggingCompanyInvitationSender>();
        services.AddSingleton<IActivityEventSummaryFormatter, DefaultActivityEventSummaryFormatter>();
        services.AddScoped<IActivityEventStore, EfActivityEventStore>();
        services.AddScoped<IEntityLinkResolutionService, EfEntityLinkResolutionService>();
        services.AddScoped<ICurrentUserCompanyService>(provider => provider.GetRequiredService<CompanyQueryService>());
        services.AddScoped<ICompanyNoteService>(provider => provider.GetRequiredService<CompanyQueryService>());
        services.AddScoped<ICompanySelectionService, CompanySelectionService>();
        services.AddScoped<ICompanyMembershipAdministrationService, CompanyMembershipAdministrationService>();
        services.AddScoped<ICompanyResponsibilityService, CompanyResponsibilityService>();
        services.AddScoped<IAccountantCollaborationService, AccountantCollaborationService>();
        services.AddScoped<CompanySetupTemplateSeeder>();
        services.AddScoped<AgentTemplateCatalogSeeder>();
        services.AddScoped<ICoreCompanyAgentSeeder, CoreCompanyAgentSeeder>();
        services.AddScoped<ICompanyLogoService, CompanyLogoService>();
        services.AddScoped<ICompanyOnboardingService, CompanyOnboardingService>();
        services.AddScoped<ITestCompanyOnboardingService, CompanyOnboardingService>();
        services.Configure<TestCompanyOptions>(configuration.GetSection(TestCompanyOptions.SectionName));
        services.AddScoped<ITestCompanyService, TestCompanyService>();
        services.AddScoped<ITestCompanyFreshService, TestCompanyFreshService>();
        services.AddScoped<ITestCompanyScheduleService, TestCompanyScheduleService>();
        services.AddScoped<ITestCompanyScheduleProcessor, TestCompanyScheduleProcessor>();
        services.AddScoped<ITestCompanyScheduledScenario, TestCompanySupplierScheduledScenario>();
        services.AddScoped<ITestCompanyResetParticipant, TestCompanyScheduleResetParticipant>();
        services.AddHostedService<TestCompanyScheduleWorker>();
        services.AddScoped<ITestCompanyPolicyService, TestCompanyPolicyService>();
        services.AddScoped<TestCompanyPopulationService>();
        services.AddScoped<ITestCompanyPopulationService>(sp => sp.GetRequiredService<TestCompanyPopulationService>());
        services.AddScoped<ITestCompanyPopulationDispatcher, TestCompanyPopulationDispatcher>();
        services.AddSingleton<ITestCompanyTemplateRegistry, TestCompanyTemplateRegistry>();
        services.AddScoped<ITestCompanyTemplateCatalogue, TestCompanyTemplateCatalogue>();
        services.AddScoped<ITestCompanyPopulationExecutorRegistry, TestCompanyPopulationExecutorRegistry>();
        services.AddScoped<ITestCompanyResetParticipant, TestCompanyTemplateRestorationParticipant>();
        services.AddScoped<ITestCompanyResetParticipant, TestCompanyDocumentResetParticipant>();
        services.AddScoped<ITestCompanyResetService, TestCompanyResetService>();
        services.AddScoped<TestCompanyWorkshopPopulationScenario>();
        services.AddScoped<ITestCompanyScenarioExecutor<VirtualCompany.Shared.Contracts.Companies.PopulateTestCompanyRequest, VirtualCompany.Shared.Contracts.Companies.TestCompanyRunDto>>(sp => sp.GetRequiredService<TestCompanyWorkshopPopulationScenario>());
        services.AddScoped<ITestCompanyScenarioDescriptor>(sp => sp.GetRequiredService<TestCompanyWorkshopPopulationScenario>());
        services.AddScoped<TestCompanyR1PopulationScenario>();
        services.AddScoped<ITestCompanyScenarioExecutor<VirtualCompany.Shared.Contracts.Companies.PopulateTestCompanyRequest, VirtualCompany.Shared.Contracts.Companies.TestCompanyRunDto>>(sp => sp.GetRequiredService<TestCompanyR1PopulationScenario>());
        services.AddScoped<ITestCompanyScenarioDescriptor>(sp => sp.GetRequiredService<TestCompanyR1PopulationScenario>());
        services.AddScoped<TestCompanyR1SupplierScenario>();
        services.AddScoped<ITestCompanyScenarioExecutor<VirtualCompany.Shared.Contracts.Companies.SendTestCompanySupplierBillsRequest, VirtualCompany.Shared.Contracts.Companies.TestCompanySupplierBillRunDto>>(sp => sp.GetRequiredService<TestCompanyR1SupplierScenario>());
        services.AddScoped<ITestCompanyScenarioDescriptor>(sp => sp.GetRequiredService<TestCompanyR1SupplierScenario>());
        services.AddScoped<TestCompanySupplierBillService>();
        services.AddScoped<ITestCompanySupplierBillService>(sp => sp.GetRequiredService<TestCompanySupplierBillService>());
        services.AddScoped<ITestCompanySupplierScenarioService>(sp => sp.GetRequiredService<TestCompanySupplierBillService>());
        services.AddScoped<ITestCompanyResetParticipant, TestCompanySupplierResetParticipant>();
        services.AddScoped<ITestCompanyScenarioExecutor<VirtualCompany.Shared.Contracts.Companies.RunTestCompanySupplierScenarioRequest, VirtualCompany.Shared.Contracts.Companies.TestCompanySupplierScenarioRunDto>, TestCompanySupplierScenarioExecutor>();
        foreach (var key in new[] { "normal", "duplicate", "missing-reference", "high-value", "credit-note", "overdue" })
            services.AddSingleton<ITestCompanyScenarioDescriptor>(new TestCompanySupplierScenarioDescriptor(key));
        services.AddScoped<ITestCompanySupplierBillDispatcher, TestCompanySupplierBillDispatcher>();
        services.AddScoped<ICompanyOnboardingWorkshopService, CompanyOnboardingWorkshopService>();
        services.AddScoped<IDocumentOnboardingService, DocumentOnboardingService>();
        services.AddScoped<DocumentOnboardingWriter>();
        services.AddScoped<ICompanyOnboardingDocumentGenerationService, CompanyOnboardingDocumentGenerationService>();
        services.AddScoped<ICompanyDocumentService, CompanyDocumentService>();
        services.AddSingleton<IMicrosoftGraphApplicationTokenProvider, MicrosoftGraphApplicationTokenProvider>();
        services.AddScoped<IDocumentRepositoryGraphAdapter, MicrosoftGraphDocumentRepositoryAdapter>();
        services.AddScoped<ICompanyDocumentRepositoryService, CompanyDocumentRepositoryService>();
        services.AddScoped<IDocumentRepositoryMicrosoftSetupAdapter, MicrosoftGraphDocumentRepositorySetupAdapter>();
        services.AddScoped<IDocumentRepositoryMicrosoftPermissionAdapter, MicrosoftGraphDocumentRepositoryPermissionAdapter>();
        services.AddSingleton<IMicrosoft365OnboardingMaterialProtector, Microsoft365OnboardingMaterialProtector>();
        services.AddSingleton<IMicrosoft365IdTokenValidator, Microsoft365IdTokenValidator>();
        services.AddScoped<DocumentRepositoryMicrosoftOnboardingService>();
        services.AddScoped<IDocumentRepositoryMicrosoftOnboardingService>(provider => provider.GetRequiredService<DocumentRepositoryMicrosoftOnboardingService>());
        services.AddScoped<IDocumentRepositoryProvisioningProcessor>(provider => provider.GetRequiredService<DocumentRepositoryMicrosoftOnboardingService>());
        services.AddHostedService<DocumentRepositoryOnboardingExpiryWorker>();
        services.AddHostedService<DocumentRepositoryProvisioningWorker>();
        services.AddScoped<ICompanyDocumentRepositoryImportService, CompanyDocumentRepositoryImportService>();
        services.AddScoped<ICompanyDocumentRepositorySynchronizationService, CompanyDocumentRepositorySynchronizationService>();
        services.AddScoped<ICompanyDocumentPublicationService, CompanyDocumentPublicationService>();
        services.AddScoped<IDocumentRepositoryRetentionService, DocumentRepositoryRetentionService>();
        services.AddScoped<IRemoteKnowledgeSourceAvailabilityGate, RemoteKnowledgeSourceAvailabilityGate>();
        services.AddScoped<ICompanyDocumentIngestionStatusService, CompanyDocumentIngestionStatusService>();
        services.AddScoped<IDocumentIngestionOrchestrator, InlineCompanyDocumentIngestionOrchestrator>();
        services.AddScoped<ITrustedCompanyDocumentIngestionService>(provider => (InlineCompanyDocumentIngestionOrchestrator)provider.GetRequiredService<IDocumentIngestionOrchestrator>());
        services.AddScoped<ICompanyDocumentVirusScanner, ClamAvCompanyDocumentVirusScanner>();
        services.AddScoped<ICompanyDocumentStorage, LocalCompanyDocumentStorage>();
        services.AddScoped<ICompanyDocumentTextExtractor, CompanyDocumentTextExtractor>();
        services.AddScoped<IKnowledgeChunker, DefaultKnowledgeChunker>();
        services.AddScoped<IDocumentExtractionService, DocumentExtractionService>();
        services.AddScoped<IBillInformationExtractor, BillInformationExtractor>();
        services.AddScoped<IEmbeddingGenerator, OpenAiCompatibleEmbeddingGenerator>();
        services.AddScoped<IKnowledgeAccessPolicyEvaluator, KnowledgeAccessPolicyEvaluator>();
        services.AddScoped<ICompanyKnowledgeIndexingProcessor, CompanyKnowledgeIndexingProcessor>();
        services.AddScoped<ICompanyKnowledgeSearchService, CompanyKnowledgeSearchService>();
        services.AddScoped<IGuidedWorkshopDocumentService, GuidedWorkshopDocumentService>();
        services.AddScoped<IRetrievalScopeEvaluator, RetrievalScopeEvaluator>();
        services.AddScoped<IGroundedContextPromptBuilder, GroundedContextPromptBuilder>();
        services.AddScoped<IGroundedPromptContextService, GroundedPromptContextService>();
        services.AddScoped<IGroundedContextRetrievalService, GroundedContextRetrievalService>();
        services.AddHostedService<CompanyKnowledgeIndexingBackgroundService>();
        services.AddHostedService<CompanyDocumentRepositoryImportBackgroundService>();
        services.AddHostedService<CompanyDocumentRepositorySynchronizationBackgroundService>();
        services.AddHostedService<DocumentRepositoryRetentionBackgroundService>();
        services.AddSingleton<IDefaultAgentCommunicationProfileProvider, DefaultAgentCommunicationProfileProvider>();
        services.AddScoped<IAgentCommunicationProfileResolver, AgentCommunicationProfileResolver>();
        services.AddScoped<IAgentRuntimeProfileResolver, PersistedAgentRuntimeProfileResolver>();
        services.AddScoped<ICompanyAgentService, CompanyAgentService>();
        services.AddScoped<IQuarterlyPlanningService, QuarterlyPlanningService>();
        services.AddScoped<IAnnualPlanningService, AnnualPlanningService>();
        services.AddScoped<IBriefingCadenceService, BriefingCadenceService>();
        services.AddScoped<CompanyGoalService>();
        services.AddScoped<ICompanyGoalCommandService>(provider => provider.GetRequiredService<CompanyGoalService>());
        services.AddScoped<ICompanyGoalQueryService>(provider => provider.GetRequiredService<CompanyGoalService>());
        services.AddScoped<ICompanyOperatingConfigurationService, CompanyOperatingConfigurationService>();
        services.AddScoped<CompanyOperatingSnapshotService>();
        services.AddScoped<ICompanyOperatingSnapshotService>(provider => provider.GetRequiredService<CompanyOperatingSnapshotService>());
        services.AddScoped<ICompanyOperatingSnapshotQueryService>(provider => provider.GetRequiredService<CompanyOperatingSnapshotService>());
        services.AddScoped<IOperatingPlanValidationService, OperatingPlanValidationService>();
        services.AddScoped<ICompanyOperatingAutonomyPolicy, CompanyOperatingAutonomyPolicy>();
        services.AddSingleton<ICompanyExternalActionReadinessRegistry, CompanyExternalActionReadinessRegistry>();
        services.AddScoped<CompanyOperatingCycleService>();
        services.AddScoped<ICompanyOperatingCycleService>(provider => provider.GetRequiredService<CompanyOperatingCycleService>());
        services.AddScoped<ICompanyOperatingCycleAutomationService>(provider => provider.GetRequiredService<CompanyOperatingCycleService>());
        services.AddScoped<ICompanyOperatingReviewAutomationService>(provider => provider.GetRequiredService<CompanyOperatingCycleService>());
        services.AddScoped<ICompanyOperatingEventService, CompanyOperatingEventService>();
        services.AddScoped<ICompanyManualReviewService, CompanyManualReviewService>();
        services.AddScoped<ITodayAgentActivityQueryService, TodayAgentActivityQueryService>();
        services.AddScoped<IOperatingCycleRequestProcessor, OperatingCycleRequestProcessor>();
        services.AddScoped<OperatingWorkDispatcher>();
        services.AddScoped<IOperatingWorkDispatcher>(provider => provider.GetRequiredService<OperatingWorkDispatcher>());
        services.AddScoped<IOperatingDispatchQueryService>(provider => provider.GetRequiredService<OperatingWorkDispatcher>());
        services.AddHostedService<CompanyOperatingCycleScheduler>();
        services.AddHostedService<OperatingWorkDispatchBackgroundService>();
        services.AddScoped<IAgentEffectiveAuthorityResolver, AgentEffectiveAuthorityResolver>();
        services.AddScoped<IAgentCapabilityCatalog, AgentCapabilityCatalog>();
        services.AddScoped<IFinanceAgentCoverageCatalogue, EffectiveFinanceAgentCoverageCatalogue>();
        services.AddScoped<FinanceAutonomyGrantService>();
        services.AddScoped<IFinanceAutonomyGrantService>(provider => provider.GetRequiredService<FinanceAutonomyGrantService>());
        services.AddScoped<IFinanceAutonomyPolicyEvaluator>(provider => provider.GetRequiredService<FinanceAutonomyGrantService>());
        services.AddScoped<FinanceAutonomyRunService>();
        services.AddScoped<IFinanceAutonomyRunService>(provider => provider.GetRequiredService<FinanceAutonomyRunService>());
        services.AddScoped<IFinanceAutonomyExecutor, FinanceAutonomyExecutor>();
        services.AddScoped<IFinanceAutonomyWorkflowTemplateService, FinanceAutonomyWorkflowTemplateService>();
        services.AddScoped<IFinanceAutonomyWorkflowOutcomeService, FinanceAutonomyWorkflowOutcomeService>();
        services.AddScoped<IFinanceAutonomyApprovalCoordinator, FinanceAutonomyApprovalCoordinator>();
        services.AddScoped<FinanceAutonomyBudgetService>();
        services.AddScoped<IFinanceAutonomyBudgetService>(provider => provider.GetRequiredService<FinanceAutonomyBudgetService>());
        services.AddScoped<FinanceAutonomyTriggerService>();
        services.AddScoped<IFinanceAutonomyTriggerService>(provider => provider.GetRequiredService<FinanceAutonomyTriggerService>());
        services.AddScoped<IAgentReasoningGateway, SharedAgentReasoningGateway>();
        services.AddScoped<IFinancePlanningContextProjector, FinancePlanningContextProjector>();
        services.AddScoped<IFinanceToolPlanner, FinanceToolPlanner>();
        services.AddSingleton<FinanceConversationExecutionRegistry>();
        services.AddScoped<IFinanceConversationExecutionService, FinanceConversationExecutionService>();
        services.AddSingleton<FinanceMutationConfirmationRegistry>();
        services.AddScoped<IFinanceMutationHandoffService, FinanceMutationHandoffService>();
        services.AddScoped<IFinanceConversationRunProcessor, FinanceConversationRunProcessor>();
        services.AddScoped<IFinanceConversationRunService, FinanceConversationRunService>();
        services.AddScoped<IAgentQuestionAnsweringService, AgentQuestionAnsweringService>();
        services.AddScoped<IAgentRoleBriefingService, AgentRoleBriefingService>();
        services.AddScoped<IAgentWorkPrioritizationService, AgentWorkPrioritizationService>();
        services.AddScoped<IAgentPlanningService, AgentPlanningService>();
        services.AddScoped<IAgentExceptionInterpretationService, AgentExceptionInterpretationService>();
        services.AddScoped<IAgentHandoffService, AgentHandoffService>();
        services.AddScoped<IAgentMemoryCandidateService, AgentMemoryCandidateService>();
        services.AddScoped<IAgentAiQualityService, AgentAiQualityService>();
        services.AddHostedService<AgentMemoryCandidateExpiryWorker>();
        services.AddScoped<IAgentBriefDraftService, OpenAiAgentBriefDraftService>();
        services.AddScoped<IAgentStatusAggregationService, AgentStatusAggregationService>();
        services.AddScoped<CompanyMemoryService>();
        services.AddScoped<CompanyTaskService>();
        services.AddScoped<ICompanyTaskService, CompanyTaskService>();
        services.AddScoped<IFocusEngine, CompanyFocusEngine>();
        services.AddScoped<IFocusCandidateSource, ApprovalFocusCandidateSource>();
        services.AddScoped<IFocusCandidateSource, TaskFocusCandidateSource>();
        services.AddScoped<IFocusCandidateSource, AlertAnomalyFocusCandidateSource>();
        services.AddScoped<IFocusCandidateSource, FinanceAlertFocusCandidateSource>();
        services.AddScoped<ITriggerToTaskMappingService, DefaultTriggerToTaskMappingService>();
        services.AddScoped<IProactiveTaskDuplicateDetector, EfProactiveTaskDuplicateDetector>();
        services.AddScoped<IProactiveTaskCreationService, ProactiveTaskCreationService>();
        services.AddScoped<ICompanyTaskCommandService, CompanyTaskCommandService>();
        services.AddScoped<IDecisionWorkService, DecisionWorkService>();
        services.AddSingleton<IScheduleExpressionValidator, CronosScheduleExpressionValidator>();
        services.AddSingleton<IScheduledTriggerNextRunCalculator, CronosScheduledTriggerNextRunCalculator>();
        services.AddSingleton<ISupportedPlatformEventTypeRegistry>(SupportedPlatformEventTypeRegistry.Instance);
        services.AddScoped<IAgentScheduledTriggerRepository, EfAgentScheduledTriggerRepository>();
        services.AddScoped<IAgentScheduledTriggerService, AgentScheduledTriggerService>();
        services.AddScoped<IAgentScheduledTriggerPollingService, AgentScheduledTriggerPollingService>();
        services.AddScoped<IAgentScheduledTriggerSchedulerCoordinator, AgentScheduledTriggerSchedulerCoordinator>();
        services.AddScoped<ITriggerExecutionAttemptRepository, EfTriggerExecutionAttemptRepository>();
        services.AddScoped<ITriggerExecutionPolicyChecker, AgentTriggerExecutionPolicyChecker>();
        services.AddScoped<ITriggerOrchestrationDispatcher, SingleAgentTriggerOrchestrationDispatcher>();
        services.AddScoped<ITriggerAuditEventWriter, TriggerAuditEventWriter>();
        services.AddScoped<ITriggerExecutionService, TriggerExecutionService>();
        services.AddScoped<ITriggerInitiatedOrchestrationService>(provider => provider.GetRequiredService<ITriggerExecutionService>());
        services.AddScoped<ITriggerEvaluationWorker, TriggerEvaluationWorker>();
        services.AddHostedService<AgentScheduledTriggerSchedulerBackgroundService>();
        services.AddSingleton<IConditionTriggerEvaluator, ConditionTriggerEvaluator>();
        services.AddScoped<IConditionTriggerEvaluationRepository, EfConditionTriggerEvaluationRepository>();
        services.AddScoped<IConditionMetricValueResolver, MissingConditionMetricValueResolver>();
        services.AddScoped<IConditionEntityFieldValueResolver, MissingConditionEntityFieldValueResolver>();
        services.AddScoped<IConditionTriggerEvaluationService, ConditionTriggerEvaluationService>();
        // Direct chat uses this facade for compatibility, but execution routes through ISingleAgentOrchestrationService.
        services.AddScoped<IDirectAgentChatOrchestrator, DirectAgentChatOrchestrator>();
        services.AddScoped<ICompanyDirectChatService, CompanyDirectChatService>();
        services.AddScoped<ISharedAgentChatService, CompanySharedAgentChatService>();
        services.AddSingleton<SharedAgentChatAnswerStream>();
        services.AddScoped<ISharedAgentChatReplyDispatcher, SharedAgentChatReplyDispatcher>();
        services.AddScoped<IAgentEmailDraftService, AgentEmailDraftService>();
        services.AddScoped<IAgentEmailDeliveryDispatcher, AgentEmailDeliveryDispatcher>();
        services.AddScoped<AgentChatActivityQuery>();
        services.AddScoped<IAgentChatActivityQuery>(provider => provider.GetRequiredService<AgentChatActivityQuery>());
        services.AddScoped<IGuidedCheckpointProvider, OpenAiGuidedCheckpointProvider>();
        services.AddScoped<IGuidedArtifactDefinition, AgentOperatingBriefGuidedArtifactDefinition>();
        services.AddScoped<IGuidedArtifactDefinition, CompanyOnboardingGuidedArtifactDefinition>();
        services.AddScoped<IGuidedWorkSessionService, GuidedWorkSessionService>();
        services.AddScoped<IGuidedResearchContinuationService>(provider => (GuidedWorkSessionService)provider.GetRequiredService<IGuidedWorkSessionService>());
        services.AddScoped<IGuidedRealtimeCallService, GuidedRealtimeCallService>();
        services.AddScoped<IGuidedVoiceToolService, GuidedVoiceToolService>();
        services.AddScoped<IGuidedEvidenceResearchService, OpenAiGuidedEvidenceResearchService>();
        services.AddHostedService<GuidedWorkRetentionWorker>();
        services.AddScoped<IPromptBuilder, StructuredPromptBuilder>();
        services.AddSingleton<ICommunicationStyleRuleChecker, CommunicationStyleRuleChecker>();
        services.AddScoped<IToolExecutor, AgentToolOrchestrationExecutor>();
        services.AddSingleton<IResponsibilityPolicyEvaluator, ResponsibilityPolicyEvaluator>();
        services.AddSingleton<IRequestedDomainClassifier, RequestedDomainClassifier>();
        services.AddScoped<IOrchestrationAuditWriter, OrchestrationAuditWriter>();
        services.AddScoped<ISingleAgentOrchestrationResolver, SingleAgentOrchestrationResolver>();
        services.AddScoped<ISingleAgentOrchestrationService, SingleAgentOrchestrationService>();
        services.AddScoped<IMultiAgentCoordinator, MultiAgentCoordinator>();
        services.AddScoped<CompanyWorkflowDefinitionSeeder>();
        services.AddKeyedScoped<IApprovalTargetHandler, AnnualPlanVersionApprovalTargetHandler>(ApprovalTargetEntityType.AnnualPlanVersion);
        services.AddKeyedScoped<IApprovalTargetHandler, TaskApprovalTargetHandler>(ApprovalTargetEntityType.Task);
        services.AddKeyedScoped<IApprovalTargetHandler, WorkflowApprovalTargetHandler>(ApprovalTargetEntityType.Workflow);
        services.AddKeyedScoped<IApprovalTargetHandler, ActionApprovalTargetHandler>(ApprovalTargetEntityType.Action);
        services.AddKeyedScoped<IApprovalTargetHandler, OperatingPlanApprovalTargetHandler>(ApprovalTargetEntityType.OperatingPlan);
        services.AddKeyedScoped<IApprovalTargetHandler, OperatingDecisionApprovalTargetHandler>(ApprovalTargetEntityType.OperatingDecision);
        services.AddScoped<ApprovalReviewMaterialHasher>();
        services.AddScoped<CompanyApprovalRequestService>();
        services.AddScoped<IApprovalRequestService>(services => services.GetRequiredService<CompanyApprovalRequestService>());
        services.AddScoped<IApprovalAutomationService>(services => services.GetRequiredService<CompanyApprovalRequestService>());
        services.AddScoped<INotificationInboxService, CompanyNotificationService>();
        services.AddScoped<IExecutiveDashboardAggregateCache, ExecutiveDashboardAggregateCache>();
        services.AddScoped<IProactiveMessageService, CompanyProactiveMessageService>();
        services.AddScoped<IBriefingUpdateJobProducer, BriefingUpdateJobProducer>();
        services.AddScoped<IBriefingInsightAggregationService, BriefingInsightAggregationService>();
        services.AddScoped<IBriefingGenerationPipeline, CompanyBriefingGenerationPipeline>();
        services.AddScoped<IBriefingUpdateJobRunner, CompanyBriefingUpdateJobRunner>();
        services.AddScoped<ICompanyBriefingService, CompanyBriefingService>();
        services.AddScoped<IDashboardBriefingSummaryService, CompanyDashboardBriefingSummaryService>();
        services.AddScoped<CompanyWorkflowService>();
        services.AddScoped<ICompanyWorkflowService>(provider => provider.GetRequiredService<CompanyWorkflowService>());
        services.AddScoped<IMobileSummaryService, CompanyMobileSummaryService>();
        services.AddSingleton<IExecutiveCockpitDashboardCache, ExecutiveCockpitDashboardCache>();
        services.AddSingleton<IExecutiveCockpitDashboardCacheInvalidator>(provider => (IExecutiveCockpitDashboardCacheInvalidator)provider.GetRequiredService<IExecutiveCockpitDashboardCache>());
        services.AddScoped<IExecutiveCockpitDashboardService, CompanyExecutiveCockpitDashboardService>();
        services.AddScoped<ITodayWorkspaceLensResolver, CompanyTodayWorkspaceLensResolver>();
        services.AddScoped<ITodayWorkspaceQueryService, CompanyTodayWorkspaceQueryService>();
        services.AddScoped<IMonthlyWorkspaceContributor, CompanyOperationMonthlyWorkspaceContributor>();
        services.AddScoped<IMonthlyWorkspaceQueryService, CompanyMonthlyWorkspaceQueryService>();
        services.AddScoped<IMonthlyReviewSnapshotService, MonthlyReviewSnapshotService>();
        services.AddScoped<IMonthlyReviewAccessService>(sp => (IMonthlyReviewAccessService)sp.GetRequiredService<IMonthlyReviewSnapshotService>());
        services.AddScoped<IWeeklyWorkspaceQueryService, CompanyWeeklyWorkspaceQueryService>();
        services.AddScoped<IWeeklyWorkspaceContributor, CompanyWeeklyWorkspaceContributor>();
        services.AddScoped<IAgentStaffOverviewQueryService, CompanyAgentStaffOverviewQueryService>();
        services.AddScoped<CompanyWorkVisibility>();
        services.AddScoped<IAuthorityExplanationQueryService, AuthorityExplanationQueryService>();
        services.AddScoped<IAgentWorkQueryService, CompanyAgentWorkQueryService>();
        services.AddScoped<IBusinessWorkEvidenceQueryService, BusinessWorkEvidenceQueryService>();
        services.AddScoped<ISupplierBillPostingApprovalQuery, SupplierBillPostingApprovalQuery>();
        services.AddScoped<ICollaborationEvidenceQueryService, CollaborationEvidenceQueryService>();

        services.AddScoped<IDepartmentDashboardConfigurationService, CompanyDepartmentDashboardConfigurationService>();
        services.AddScoped<IExecutiveCockpitKpiQueryService, CompanyExecutiveCockpitKpiQueryService>();
        services.AddScoped<IWorkflowScheduleTriggerService>(provider => provider.GetRequiredService<CompanyWorkflowService>());
        services.AddScoped<ExecutionExceptionService>();
        services.AddScoped<IExecutionExceptionRecorder>(provider => provider.GetRequiredService<ExecutionExceptionService>());
        services.AddScoped<IExecutionExceptionQueryService>(provider => provider.GetRequiredService<ExecutionExceptionService>());
        services.AddScoped<CompanyAlertService>();
        services.AddScoped<ICompanyAlertService>(provider => provider.GetRequiredService<CompanyAlertService>());
        services.AddScoped<IEscalationRepository, EfEscalationRepository>();
        services.AddScoped<IEscalationPolicyEvaluationService, EscalationPolicyEvaluationService>();
        services.AddScoped<IEscalationQueryService, EfEscalationQueryService>();
        services.AddScoped<IInternalWorkflowEventTriggerService>(provider => provider.GetRequiredService<CompanyWorkflowService>());
        services.AddScoped<IWorkflowSchedulePollingService, WorkflowSchedulePollingService>();
        services.AddScoped<ICompanyTaskQueryService>(provider => provider.GetRequiredService<CompanyTaskService>());
        services.AddScoped<ICompanyMemoryService>(provider => provider.GetRequiredService<CompanyMemoryService>());
        services.AddScoped<IMemoryRetrievalService>(provider => provider.GetRequiredService<CompanyMemoryService>());
        services.AddScoped<IAgentAssignmentGuard, CompanyAgentAssignmentGuard>();
        services.AddScoped<CompanyAgentToolExecutionService>();
        services.AddScoped<IAgentToolExecutionService>(provider => provider.GetRequiredService<CompanyAgentToolExecutionService>());
        services.AddScoped<SharedAgentChatTools>();
        services.AddScoped<IAgentToolPolicyPreviewService>(provider => provider.GetRequiredService<CompanyAgentToolExecutionService>());
        services.AddScoped<IFinanceDurableToolExecutionService>(provider => provider.GetRequiredService<CompanyAgentToolExecutionService>());
        services.AddScoped<IFinanceAgentAuthorizationService, FinanceAgentAuthorizationService>();
        services.AddScoped<IPolicyGuardrailEngine, PolicyGuardrailEngine>();
        services.AddSingleton<ICompanyToolRegistry, StaticCompanyToolRegistry>();
        services.AddSingleton<IInsightScoringService, DefaultInsightScoringService>();
        services.AddSingleton<IActionDeepLinkResolver, DefaultActionDeepLinkResolver>();
        services.AddScoped<IActionInsightService, CompanyActionInsightService>();
        services.AddScoped<InternalCompanyToolContract>();
        services.AddScoped<IInternalCompanyToolContract, TaskDraftToolAdapter>();
        services.AddScoped<ITaskTypePolicyService, TaskTypePolicyService>();
        services.AddScoped<ITaskTypePolicyEvaluator, TaskTypePolicyEvaluator>();
        services.AddScoped<IExecutionControlService, ExecutionControlService>();
        services.AddScoped<IAgentSupervisionReportService, AgentSupervisionReportService>();
        services.AddScoped<IDurableTaskToolExecutionService>(provider=>provider.GetRequiredService<CompanyAgentToolExecutionService>());
        services.AddScoped<ICompanyToolExecutor, NoOpCompanyToolExecutor>();
        services.AddScoped<CompanyContextResolutionMiddleware>();
        services.AddScoped<IAuthorizationHandler, CompanyMembershipAuthorizationHandler>();
        services.AddScoped<IAuthorizationHandler, CompanyMembershipResourceAuthorizationHandler>();
        services.AddScoped<ICompanyMembershipContextResolver, CompanyMembershipContextResolver>();
        services.AddScoped<IAuthorizationHandler, CompanyMembershipRoleAuthorizationHandler>();
        services.AddScoped<IAuthorizationHandler, CompanyMembershipRoleResourceAuthorizationHandler>();
        services.AddScoped<IAuthorizationHandler, CompanyPermissionAuthorizationHandler>();
        services.AddScoped<IAuthorizationHandler, CompanyPermissionResourceAuthorizationHandler>();

        services.AddVirtualCompanyAuthentication(configuration);

        return services;
    }

}
