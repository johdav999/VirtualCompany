using VirtualCompany.Application.Sales;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Application.Marketing;

public interface ICampaignAcquisitionService
{
    Task<CampaignAcquisitionReport?> ReportAsync(Guid companyId, Guid campaignId, CancellationToken ct);
    Task<bool> SaveWelcomeAsync(Guid companyId, Guid campaignId, SaveWelcomeEmails request, Guid actorId, CancellationToken ct);
    Task<bool> ConfirmDemoAsync(Guid companyId, Guid campaignId, Guid meetingId, Guid actorId, CancellationToken ct);
    Task<CampaignOfferLink?> IssueAsync(Guid companyId, Guid campaignId, Guid variantId, int briefVersion, Guid actorId, CancellationToken ct);
    Task<PublicCampaignOffer?> OpenAsync(string token, CancellationToken ct);
    Task<bool> SubmitAsync(string token, CampaignInquiry inquiry, CancellationToken ct);
}

public sealed record CampaignInquirySource(Guid CompanyId, Guid CampaignId, Guid VariantId, int BriefVersion, Guid? ApprovalId = null, Guid? OfferingRevisionId = null);

public interface ICampaignInquiryCapture
{
    Task<WebsiteLeadSubmissionResponse> SubmitCampaignAsync(CampaignInquirySource source, WebsiteLeadSubmissionRequest request, CancellationToken ct);
}
