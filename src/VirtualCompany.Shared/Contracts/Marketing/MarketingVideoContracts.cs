namespace VirtualCompany.Shared.Contracts.Marketing;

public sealed record CreateMarketingVideoRequest(int ExpectedBriefVersion, int DurationSeconds = 12,
    string Format = "portrait", string Workflow = "template", bool Narration = false,
    string MusicProvider = "cinetic", string NarrationProvider = "openai", string? VoiceoverScript = null,
    string? Headline = null, string? OnScreenMessage = null, string? OnScreenCallToAction = null, string? VoiceId = null, string? VideoPrompt = null);

public sealed record MarketingVideoDto(Guid Id, Guid BriefId, int BriefVersion, Guid? CampaignId,
    string Title, string State, int Progress, string? FailureCode, string? FailureSummary,
    Guid? AssetId, int DurationSeconds, string Format, string Workflow, bool Narration,
    string QaJson, DateTime CreatedUtc, DateTime UpdatedUtc, Guid FamilyId = default,
    int VersionNumber = 1, Guid? ParentProductionId = null, string Feedback = "", string OutputSha256 = "",
    string ApprovalState = "unreviewed", int ReviewVersion = 1, Guid? ApprovalId = null,
    Guid? ApprovedByUserId = null, DateTime? ApprovedUtc = null, bool IsLatest = true, bool IsApproved = false);

public sealed record ReviseMarketingVideoRequest(int ExpectedReviewVersion, string ExpectedChecksum, string Feedback,
    string? Headline = null, string? Message = null, string? CallToAction = null,
    int? DurationSeconds = null, string? Format = null);
public sealed record ReviewMarketingVideoRequest(int ExpectedReviewVersion, string ExpectedChecksum);
public sealed record ApproveMarketingVideoRequest(Guid ApprovalId, string ReviewToken, Guid ClientRequestId,
    bool ReviewedPictureAndSound);
public sealed record MarketingVideoApprovalReview(Guid ApprovalId, string Token, bool CanApprove,
    bool ProposalChanged, int VersionNumber, string Checksum, string Reviewer, string Summary);

public sealed record MarketingVideoConfiguration(bool Enabled, bool AiEnabled);

public sealed record PublishMarketingVideoRequest(Guid ConnectionId, string DestinationReference,
    string Caption, string ExpectedChecksum, DateTime? ScheduledUtc = null);

public sealed record MarketingNarrationVoice(string Id, string Name);
