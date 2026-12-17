namespace VirtualCompany.Web.Services;

public sealed partial class MarketingApiClient
{
    public async Task<MarketingDashboardViewModel> GetWorkspaceSectionAsync(Guid companyId, string section, Guid? campaignId, CancellationToken ct = default)
    {
        var data = new MarketingDashboardViewModel(companyId, DateTime.UtcNow, [], [], [], [], [], [], [], [], []);
        Task<IReadOnlyList<T>> List<T>(string endpoint) =>
            GetAsync<IReadOnlyList<T>>(companyId, $"api/marketing/{endpoint}", ct);

        if (section is "Content" or "Studio" or "Channels")
        {
            var briefs = await List<MarketingContentBriefViewModel>("content");
            return data with { Content = campaignId.HasValue ? briefs.Where(x => x.CampaignId == campaignId).ToArray() : briefs };
        }
        if (section is "Plans" or "Objectives" or "Strategy")
            return data with { Objectives = await List<MarketingObjectiveViewModel>("objectives") };
        if (section == "Experiments")
        {
            var experiments = await List<MarketingExperimentViewModel>("experiments");
            return data with { Experiments = campaignId.HasValue ? experiments.Where(x => x.CampaignId == campaignId).ToArray() : experiments };
        }
        if (section == "Handoffs")
        {
            var handoffs = await List<MarketingSalesHandoffViewModel>("handoffs");
            return data with { Handoffs = campaignId.HasValue ? handoffs.Where(x => x.CampaignId == campaignId).ToArray() : handoffs };
        }
        if (section == "Audiences")
            return data with { QualificationDefinitions = await List<MarketingQualificationDefinitionViewModel>("qualification-definitions"),
                QualificationEvaluations = await List<MarketingQualificationEvaluationViewModel>("qualification-evaluations") };
        return data;
    }

    public Task<RoleAgentAnalysisViewModel> AnalyzeWorkspaceAsync(Guid companyId, Guid agentId, string analysisType, string objective,
        Guid? subjectId, string? scope, CancellationToken ct = default) =>
        SendAsync<object, RoleAgentAnalysisViewModel>(companyId, HttpMethod.Post, $"api/marketing/agents/{agentId:D}/analysis",
            new { analysisType, horizonDays = 30, objective, subjectId, workspaceScope = scope }, ct);
}
