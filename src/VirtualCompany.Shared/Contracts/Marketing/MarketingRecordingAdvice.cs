namespace VirtualCompany.Shared.Contracts.Marketing;

public sealed record MarketingRecordingPlanRequest(string Brief, int DurationSeconds = 30,
    string Format = "portrait", bool Narration = true);

public sealed record MarketingRecordingPlan(Guid RunId, string Summary, MarketingRecordingPreset Preset,
    IReadOnlyList<MarketingRecordingShot> Shots);

public sealed record MarketingRecordingPreset(int DurationSeconds, string Format, bool Narration,
    int Width, int Height, int FramesPerSecond);

public sealed record MarketingRecordingShot(string Title, string Direction, int DurationSeconds);

public sealed record MarketingRecordingCutRequest(Guid RecordingId, string Brief, long DurationMs,
    int TargetDurationSeconds, string Format, IReadOnlyList<MarketingRecordingMarker> Markers,
    string? Transcript = null, IReadOnlyList<MarketingRecordingFrame>? Frames = null, string? NarrationLanguage = null);

public sealed record MarketingRecordingFrame(long AtMs, string JpegBase64);

public sealed record MarketingRenderCritiqueRequest(Guid JobId, string Sha256, string Brief,
    string? CallToAction, string? ContentLanguage, bool AcceptsFrameTransfer);

public sealed record MarketingRenderFinding(long SourceTimeUs, string Observation, string Suggestion);

public sealed record MarketingRenderCritique(Guid RunId, Guid JobId, string Sha256, string Summary,
    IReadOnlyList<MarketingRenderFinding> Findings);

public sealed record MarketingRecordingCut(Guid RunId, string Summary, string Format,
    IReadOnlyList<MarketingRecordingSegment> Segments, string NarrationScript,
    IReadOnlyList<MarketingRecordingCaption> Captions);

public sealed record MarketingRecordingSegment(long StartMs, long EndMs, string Reason);

public sealed record MarketingRecordingCaption(long StartMs, long EndMs, string Text);

public sealed record MarketingRecordingNarrationConfiguration(bool Enabled);

public sealed record MarketingRecordingNarrationRequest(Guid RecordingId, string Script, bool ReviewedAndAcceptsProviderUse,
    string? Language = null);
