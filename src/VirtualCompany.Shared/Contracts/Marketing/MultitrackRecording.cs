namespace VirtualCompany.Shared.Contracts.Marketing;

public sealed record CaptureSource(string SourceId, string Role, string Label, string Kind);
public sealed record CaptureCapabilities(bool Available, IReadOnlyList<CaptureSource> Sources);
public sealed record CaptureTrack(Guid TrackId, string Role, string SourceId, bool Required);
public sealed record CaptureConfiguration(int SchemaVersion, int Fps, int Width, int Height,
    int MaxDurationSeconds, IReadOnlyList<CaptureTrack> Tracks);
public sealed record CaptureSession(Guid Id, string State);
public sealed record CaptureSessionList(IReadOnlyList<CaptureSession> Sessions, Guid? NextCursor = null);
public sealed record CaptureMedia(Guid AssetId, string Kind, string Sha256, long DurationUs, string? DisplayName = null);
public sealed record CaptureLibrary(IReadOnlyList<CaptureMedia> Assets, Guid? NextCursor = null);
public sealed record CaptureSegment(Guid AssetId, string Sha256, long StartUs, long SourceInUs, long DurationUs,
    long DroppedFrames = 0);
public sealed record CaptureManifestTrack(string Kind, string Role, IReadOnlyList<CaptureSegment> Segments,
    Guid? TrackId = null, bool? Required = null);
public sealed record CaptureDiscontinuity(Guid TrackId, long AtUs, string Code);
public sealed record CaptureManifest(Guid SessionId, long DurationUs, IReadOnlyList<CaptureManifestTrack> Tracks,
    IReadOnlyList<CaptureDiscontinuity>? Discontinuities = null);
public sealed record MediaTimelineClip(Guid AssetId, string Sha256, string Kind, long SourceInUs,
    long TimelineStartUs, long DurationUs, int Layer,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] double? GainDb = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] CaptureRectangle? Rect = null);
public sealed record CaptureRectangle(int X, int Y, int Width, int Height);
public sealed record MediaTimeline(int SchemaVersion, string Template, long DurationUs, int Width, int Height, int Fps,
    IReadOnlyList<MediaTimelineClip> Clips);
public sealed record CaptureRenderResult(string? Sha256, bool TechnicalQaPassed);
public sealed record CaptureRenderJob(Guid Id, string State, CaptureRenderResult? Result);
