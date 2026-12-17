using VirtualCompany.Application.Marketing;

namespace VirtualCompany.Web.Services;

public sealed partial class MarketingApiClient
{
    public Task<MarketingCampaignGoalEdit> GetCampaignGoalAsync(Guid companyId, Guid campaignId, CancellationToken ct = default) =>
        GetAsync<MarketingCampaignGoalEdit>(companyId, $"api/marketing/campaign-drafts/{campaignId:D}/goal", ct);

    public Task SaveCampaignGoalAsync(Guid companyId, Guid campaignId, MarketingCampaignGoalEdit input, CancellationToken ct = default) =>
        SendNoContentAsync(companyId, HttpMethod.Put, $"api/marketing/campaign-drafts/{campaignId:D}/goal", input, ct);

    public Task<MarketingCampaignDefaults> GetCampaignDefaultsAsync(Guid companyId, CancellationToken ct = default) =>
        GetAsync<MarketingCampaignDefaults>(companyId, "api/marketing/campaign-drafts/defaults", ct);

    public Task<MarketingCampaignCreated> CreateCampaignAsync(Guid companyId, CreateMarketingCampaign input, CancellationToken ct = default) =>
        SendAsync<CreateMarketingCampaign, MarketingCampaignCreated>(companyId, HttpMethod.Post, "api/marketing/campaign-drafts", input, ct);
}
