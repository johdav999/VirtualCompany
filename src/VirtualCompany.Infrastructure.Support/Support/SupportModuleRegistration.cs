using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Cockpit;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Support;
using VirtualCompany.Application.Orchestration;
using VirtualCompany.Application.GuidedWork;

namespace VirtualCompany.Infrastructure.Support;

public static class SupportModuleRegistration
{
    public static IServiceCollection AddSupportInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<SupportOperationsWorkerOptions>(
            configuration.GetSection(SupportOperationsWorkerOptions.SectionName));
        services.AddHostedService<SupportOperationsBackgroundService>();
        services.Configure<SupportDiscordOptions>(configuration.GetSection(SupportDiscordOptions.SectionName));
        services.AddHttpClient<IDiscordSupportApi, DiscordSupportApi>(client => client.Timeout = TimeSpan.FromSeconds(20));
        services.AddScoped<ISupportDiscordConnectionService, SupportDiscordConnectionService>();
        services.AddScoped<SupportDiscordInteractions>();
        services.AddScoped<ISupportDiscordInteractions>(sp => sp.GetRequiredService<SupportDiscordInteractions>());
        services.AddScoped<SupportDiscordTicketIntake>();
        services.AddScoped<SupportDiscordTicketHandoff>();
        services.AddScoped<SupportDiscordQuestionClassifier>();
        services.AddScoped<SupportDiscordChannelIntake>();
        services.AddScoped<ISupportDiscordProcessor, SupportDiscordProcessor>();
        services.AddScoped<ISupportDiscordReplySender, SupportDiscordReplySender>();
        services.AddHostedService<SupportDiscordBackgroundService>();
        services.AddHostedService<SupportDiscordIntakeBackgroundService>();
        services.AddHostedService<SupportDiscordGatewayService>();
        services.AddScoped<ISupportCaseService, SupportCaseService>();
        services.AddScoped<ISupportCustomerPortal, SupportCustomerPortal>();
        services.AddScoped<ISupportCustomerArticles, SupportCustomerArticles>();
        services.AddScoped<ISupportOperationalReportService, SupportOperationalReportService>();
        services.AddScoped<ISupportQualityService, SupportQualityService>();
        services.AddScoped<ISupportMailboxIngestionService, SupportMailboxIngestionService>();
        services.AddScoped<ISupportSignatureSettings, SupportSignatureSettingsService>();
        services.AddScoped<ISupportIntakeEvidenceService, SupportIntakeEvidenceService>();
        services.AddScoped<SupportMailAttachmentArchive>();
        services.AddScoped<ISupportContextResolutionService, SupportContextResolutionService>();
        services.AddScoped<ISupportTriageService, SupportTriageService>();
        services.AddScoped<ISupportOutboundEmailSender, SupportMailboxOutboundEmailSender>();
        services.AddScoped<ISupportReplyDeliveryDispatcher, SupportReplyDeliveryDispatcher>();
        services.AddScoped<ISupportKnowledgeContextProvider, SupportKnowledgeContextProvider>();
        services.AddScoped<ISupportMailboxRoutingService, SupportMailboxRoutingService>();
        services.AddScoped<ISupportReplySourceAccess, SupportReplySourceAccess>();
        services.AddScoped<ISupportReplySafetyPolicy, DeterministicSupportReplySafetyPolicy>();
        services.AddScoped<ISupportReplyDraftService, SupportReplyDraftService>();
        services.AddScoped<ISupportToolActionService, SupportToolActionService>();
        services.AddScoped<ISupportAgentOrchestrationService, SupportAgentOrchestrationService>();
        services.AddScoped<ISupportRefundWorkflowService, SupportRefundWorkflowService>();
        services.AddScoped<ISupportRefundApprovalOutcomeHandler, SupportRefundApprovalOutcomeHandler>();
        services.AddScoped<ISupportRefundFinanceService, SupportRefundFinanceService>();
        services.AddScoped<ISupportSlaMonitor, SupportSlaMonitor>();
        services.AddScoped<ISupportSlaPolicyService, SupportSlaPolicyService>();
        services.AddScoped<IGuidedArtifactDefinition, SupportSlaGuidedArtifactDefinition>();
        services.AddScoped<ISupportKnowledgeGapService, SupportKnowledgeGapService>();
        services.AddScoped<ISupportAnalyticsService, SupportAnalyticsService>();
        services.AddScoped<ISupportMemoryUpdateService, SupportMemoryUpdateService>();
        services.AddScoped<ISupportMemoryReviewService, SupportMemoryReviewService>();
        services.AddScoped<ISupportAgentAnalysisService, SupportAgentAnalysisService>();
        services.AddScoped<ISupportAgentDecisionService, SupportAgentDecisionService>();
        services.AddScoped<ICompanyOperatingSnapshotContributor, SupportOperatingSnapshotContributor>();
        services.AddScoped<ITodayWorkspaceContributor, SupportTodayWorkspaceContributor>();
        services.AddScoped<IMonthlyWorkspaceContributor, SupportMonthlyWorkspaceContributor>();
        services.AddScoped<IWeeklyWorkspaceContributor, SupportWeeklyWorkspaceContributor>();
        return services;
    }
}
