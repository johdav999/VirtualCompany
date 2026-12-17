using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Application.Marketing;

public interface IMarketingRecordingAdviceService
{
    Task<MarketingRecordingPlan> PlanAsync(Guid companyId, Guid agentId, Guid actorUserId,
        MarketingRecordingPlanRequest request, CancellationToken ct);

    Task<MarketingRecordingCut> RecommendCutAsync(Guid companyId, Guid agentId, Guid actorUserId,
        MarketingRecordingCutRequest request, CancellationToken ct);

    Task<MarketingRenderCritique> CritiqueRenderAsync(Guid companyId, Guid agentId, Guid actorUserId,
        MarketingRenderCritiqueRequest request, IMarketingRenderEvidenceSource evidence, CancellationToken ct);
}

public sealed record MarketingRenderFrame(long SourceTimeUs, string JpegBase64);
public sealed record MarketingRenderEvidence(Guid JobId, string Sha256, IReadOnlyList<MarketingRenderFrame> Frames);

public interface IMarketingRenderEvidenceSource
{
    Task<MarketingRenderEvidence> ReadAsync(Guid companyId, Guid jobId, Guid actorId, CancellationToken ct);
}

public sealed class MarketingRecordingAdviceException(string code) : Exception(code)
{
    public const string InvalidInput = "invalid_recording_advice_input";
    public const string ModelUnavailable = "recording_advice_unavailable";
    public const string UnusableDraft = "recording_advice_unusable";
    public const string NarrationReviewRequired = "recording_narration_review_required";
    public const string NarrationUnavailable = "recording_narration_unavailable";
    public const string NarrationOutcomeUnknown = "recording_narration_outcome_unknown";
    public const string NarrationUnusable = "recording_narration_unusable";
    public const string ExportChanged = "recording_export_changed";
    public const string ExportUnavailable = "recording_export_unavailable";
    public const string FrameConsentRequired = "recording_export_consent_required";

    public string Code { get; } = code;
}
