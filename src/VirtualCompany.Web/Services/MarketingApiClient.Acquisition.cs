using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Web.Services;

public sealed partial class MarketingApiClient
{
    private static string AcquisitionPath(Guid campaignId) => $"api/marketing/campaigns/{campaignId:D}/acquisition";
    public Task<CampaignAcquisitionReport> GetAcquisitionAsync(Guid companyId, Guid campaignId) =>
        GetAsync<CampaignAcquisitionReport>(companyId, AcquisitionPath(campaignId), default);
    public Task<CampaignOfferLink> IssueOfferLinkAsync(Guid companyId, Guid campaignId, CampaignOfferVersion offer) =>
        SendAsync<object, CampaignOfferLink>(companyId, HttpMethod.Post,
            $"{AcquisitionPath(campaignId)}/offers/{offer.Id:D}/versions/{offer.BriefVersion}/link", new {}, default);
    public Task<bool> SaveWelcomeEmailsAsync(Guid companyId, Guid campaignId, SaveWelcomeEmails input) =>
        SendAsync<SaveWelcomeEmails, bool>(companyId, HttpMethod.Post, $"{AcquisitionPath(campaignId)}/welcome", input, default);
    public Task<bool> ConfirmCampaignDemoAsync(Guid companyId, Guid campaignId, Guid meetingId) =>
        SendAsync<object, bool>(companyId, HttpMethod.Post, $"{AcquisitionPath(campaignId)}/meetings/{meetingId:D}/confirm-demo", new {}, default);
    public Task<MarketingJourneyViewModel> SubmitJourneyApprovalAsync(Guid companyId, Guid journeyId, bool synchronize) =>
        JourneyTransitionAsync(companyId, journeyId, synchronize ? "synchronize-approval" : "submit", default);
}
