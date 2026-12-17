using Microsoft.Extensions.Localization;
using VirtualCompany.Web.Localization.Formatting;
using VirtualCompany.Web.Localization.Marketing;

namespace VirtualCompany.Web.Services;

public static class WebApiClientRegistration
{
    public static IServiceCollection AddVirtualCompanyApiClients(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddScoped<ICompanyApiTransport, CompanyApiTransport>();
        services.AddScoped(sp => new ProductsApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new ReportingApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new CompanyDocumentApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new DecisionWorkApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new BriefingCadenceApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new AnnualPlanningApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new StrategicScenarioApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new QuarterlyPlanningApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new SalesManagementApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new MarketingManagementApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new FinanceRollingPlanningApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new SupportQualityApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped<SupportCustomerApiClient>();
        services.AddScoped(sp => new PublicSupportCustomerApiClient(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { BaseAddress = sp.GetRequiredService<ICompanyApiTransport>().BaseAddress, Timeout = TimeSpan.FromSeconds(15) }));
        services.AddScoped(sp => new SalesOperationalApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped<DocumentRepositoryApiClient>(sp => new(
            sp.GetRequiredService<ICompanyApiTransport>(),
            IsOffline(sp),
            sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped<IDocumentRepositoryApiClient>(sp => sp.GetRequiredService<DocumentRepositoryApiClient>());
        services.AddScoped(sp => new SalesBrowserRoomApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new SalesBrowserGuestApiClient(new HttpClient
        { BaseAddress = sp.GetRequiredService<ICompanyApiTransport>().BaseAddress, Timeout = TimeSpan.FromSeconds(10) }));
        services.AddScoped<CompanyContextDiagnostics>();
        services.AddScoped(sp => new OnboardingApiClient(
            sp.GetRequiredService<HttpClient>(),
            IsOffline(sp),
            sp.GetRequiredService<ICompanyPresentationContext>(),
            sp.GetRequiredService<IApiProblemMessageResolver>(),
            sp.GetRequiredService<CompanyContextDiagnostics>()));
        services.AddScoped(sp => new AgentApiClient(sp.GetRequiredService<HttpClient>(), IsOffline(sp), sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped(sp => new WorkflowApiClient(sp.GetRequiredService<HttpClient>(), IsOffline(sp)));
        services.AddScoped(sp => new ApprovalApiClient(sp.GetRequiredService<HttpClient>(), IsOffline(sp)));
        services.AddScoped(sp => new InboxApiClient(sp.GetRequiredService<HttpClient>(), IsOffline(sp)));
        services.AddScoped(sp => new AuditApiClient(sp.GetRequiredService<HttpClient>(), IsOffline(sp)));
        services.AddScoped(sp => new TaskApiClient(sp.GetRequiredService<HttpClient>(), IsOffline(sp)));
        services.AddScoped(sp => new DirectChatApiClient(sp.GetRequiredService<HttpClient>(), IsOffline(sp)));
        services.AddScoped(sp => new SharedAgentChatApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp),
            diagnostics: sp.GetRequiredService<CompanyContextDiagnostics>()));
        services.AddScoped(sp => new ExecutiveCockpitApiClient(sp.GetRequiredService<HttpClient>(), IsOffline(sp)));
        services.AddScoped(sp => new AgentStaffOverviewApiClient(
            sp.GetRequiredService<ICompanyApiTransport>(),
            IsOffline(sp),
            sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped(sp => new AgentWorkApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new TaskTypePolicyApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new ExecutionControlApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new AgentSupervisionApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new ActionInsightApiClient(sp.GetRequiredService<HttpClient>(), IsOffline(sp)));
        services.AddScoped(sp => new TodayFocusApiClient(sp.GetRequiredService<HttpClient>(), IsOffline(sp)));
        services.AddScoped<TodayWorkspaceApiClient>(sp => new(
            sp.GetRequiredService<ICompanyApiTransport>(),
            IsOffline(sp)));
        services.AddScoped<ITodayWorkspaceApiClient>(sp => sp.GetRequiredService<TodayWorkspaceApiClient>());
        services.AddScoped<MonthlyWorkspaceApiClient>(sp => new(
            sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped<IMonthlyWorkspaceApiClient>(sp => sp.GetRequiredService<MonthlyWorkspaceApiClient>());
        services.AddScoped<IMonthlyReviewApiClient>(sp => new MonthlyReviewApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped<IWeeklyWorkspaceApiClient>(sp => new WeeklyWorkspaceApiClient(
            sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped<ResponsibilitySettingsApiClient>(sp => new ResponsibilitySettingsApiClient(
            sp.GetRequiredService<ICompanyApiTransport>(),
            IsOffline(sp),
            sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped<IResponsibilitySettingsApiClient>(sp => sp.GetRequiredService<ResponsibilitySettingsApiClient>());
        services.AddScoped(sp => new ActivityFeedApiClient(sp.GetRequiredService<HttpClient>(), IsOffline(sp)));
        services.AddScoped<CompanyOperationApiClient>();
        services.AddScoped(sp => new FinanceApiClient(
            sp.GetRequiredService<ICompanyApiTransport>(),
            sp.GetRequiredService<ILogger<FinanceApiClient>>(),
            IsOffline(sp),
            configuration["FinanceUi:SourceFilter"],
            sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped<TreasuryWorkspaceUsageTelemetry>();
        services.AddScoped(sp => new DashboardSummaryApiClient(sp.GetRequiredService<HttpClient>(), IsOffline(sp)));
        services.AddScoped(sp => new SalesApiClient(sp.GetRequiredService<HttpClient>(), IsOffline(sp), sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped(sp => new SalesMeetingSessionApiClient(
            sp.GetRequiredService<ICompanyApiTransport>(),
            IsOffline(sp),
            sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped(sp => new SalesPresentationPreparationApiClient(
            sp.GetRequiredService<ICompanyApiTransport>(),
            IsOffline(sp),
            sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped(sp => new TeamsCallControlApiClient(
            sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new TeamsPresenterAdminApiClient(
            sp.GetRequiredService<HttpClient>(), IsOffline(sp)));
        services.AddScoped(sp => new TestCompanyApiClient(sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp), sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped(sp => new DemoScenarioApiClient(
            sp.GetRequiredService<HttpClient>(),
            sp.GetRequiredService<ICompanyApiTransport>(),
            IsOffline(sp),
            sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped(sp => new SalesPresentationDeckApiClient(
            sp.GetRequiredService<ICompanyApiTransport>(),
            IsOffline(sp),
            sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped(sp => new SalesPresentationPresetApiClient(
              sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp),
              sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped(sp => new SalesPresentationRunApiClient(
              sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp),
              sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped(sp => new SalesPresentationAdHocApiClient(
              sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp),
              sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped<SalesPresentationPreparationTelemetry>();
        services.AddScoped<SalesNarrationApiClient>();
        services.AddScoped(sp => new SalesPresentationRuntimeClient(
            sp.GetRequiredService<ICompanyApiTransport>(),
            sp.GetRequiredService<HttpClient>(),
            IsOffline(sp)));
        services.AddScoped(sp => new SalesMeetingCaptureApiClient(
            sp.GetRequiredService<ICompanyApiTransport>(),
            IsOffline(sp),
            sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped(sp => new SalesMeetingRealtimeApiClient(
            sp.GetRequiredService<ICompanyApiTransport>(),
            IsOffline(sp),
            sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped(sp => new SalesMeetingClosingApiClient(
            sp.GetRequiredService<ICompanyApiTransport>(),
            IsOffline(sp),
            sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped(sp => new SalesMeetingTranscriptReconciliationApiClient(
            sp.GetRequiredService<ICompanyApiTransport>(),
            IsOffline(sp),
            sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped(sp => new SalesBrowserMeetingApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new SalesMeetingChangeProposalApiClient(
            sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp),
            sp.GetRequiredService<IApiProblemMessageResolver>()));
        services.AddScoped<CompanyLogoApiClient>();
        services.AddScoped(sp => new MarketingApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp),
            configuration["Marketing:ChannelOAuth:CallbackUri"]));
        services.AddScoped(sp => new MarketingOperationalApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp),
            sp.GetRequiredService<IStringLocalizer<MarketingResources>>()));
        services.AddScoped(sp => new GuidedWorkApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new SalesAutomationApiClient(sp.GetRequiredService<ICompanyApiTransport>(), IsOffline(sp)));
        services.AddScoped(sp => new SupportApiClient(sp.GetRequiredService<HttpClient>(), IsOffline(sp), sp.GetRequiredService<IApiProblemMessageResolver>(), sp.GetRequiredService<ICompanyApiTransport>()));
        services.AddScoped<FinanceIntegrationApplicationApiClient>();
        services.AddScoped<AccountantCollaborationApiClient>();
        return services;
    }

    private static bool IsOffline(IServiceProvider provider)
    {
        var configuration = provider.GetRequiredService<IConfiguration>();
        if (!string.IsNullOrWhiteSpace(configuration["ApiBaseUrl"]))
        {
            return false;
        }

        var context = provider.GetRequiredService<IHttpContextAccessor>().HttpContext;
        if (context is null)
        {
            return true;
        }

        return string.Equals(context.Request.Host.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            context.Request.Host.Host is "127.0.0.1" or "::1";
    }
}
