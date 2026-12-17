namespace VirtualCompany.Shared.Contracts.Marketing;

public sealed record CampaignOfferVersion(Guid Id, string Name, int Version, string Body, string CallToAction, int BriefVersion);
public sealed record CampaignWelcomeStep(int Number, int DelayDays, string Subject, string Body, int Enrolled, int Sent);
public sealed record CampaignMeetingCandidate(Guid Id, string Title, DateTime StartsUtc, bool ConfirmedDemo);
public sealed record CampaignAcquisitionReport(string CampaignName, bool AcceptingInquiries,
    IReadOnlyList<CampaignOfferVersion> Offers, IReadOnlyList<CampaignWelcomeStep> WelcomeSteps,
    int Inquiries, int QualifiedLeads, int AcceptedHandoffs, int ScheduledMeetings, int Enrollments,
    string WelcomeRevision, bool CanEditWelcome, int WithoutConsent, int Suppressed, int FollowUpUnavailable,
    int AcceptedDemos, IReadOnlyList<CampaignMeetingCandidate> Meetings, bool CaptureConfigured = false, bool OutboundEnabled = false,
    bool MailboxConnected = false, VirtualCompany.Shared.Contracts.Products.OfferingRevisionDto? CatalogOffer = null,
    bool CatalogUnavailable = false);
public sealed record WelcomeEmailDraft(int DelayDays, string Subject, string Body);
public sealed record SaveWelcomeEmails(string Revision, IReadOnlyList<WelcomeEmailDraft> Steps);
public sealed record CampaignOfferLink(string? Token, Guid ApprovalId, string Status);
public sealed record PublicCampaignOffer(string Body, string CallToAction, bool HasFollowUp);
public sealed record CampaignInquiry(Guid SubmissionId, string Email, string Name, string? CompanyName,
    string? Message, bool FollowUpConsent, IReadOnlyDictionary<string,string?>? Utm);
