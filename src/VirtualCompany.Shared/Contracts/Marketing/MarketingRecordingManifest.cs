namespace VirtualCompany.Shared.Contracts.Marketing;

/// <summary>Portable recording folder contract. Track paths are single file names relative to the manifest.</summary>
public sealed record MarketingRecordingManifest(
    int SchemaVersion,
    Guid Id,
    string Title,
    string CaptureMode,
    DateTimeOffset StartedUtc,
    long DurationMs,
    string State,
    IReadOnlyList<MarketingRecordingTrack> Tracks,
    IReadOnlyList<MarketingRecordingMarker> Markers)
{
    public const int CurrentSchemaVersion = 1;
}

public sealed record MarketingRecordingTrack(
    string Id,
    string Kind,
    string Name,
    string FileName,
    string ContentType,
    long OffsetMs,
    long DurationMs);

public sealed record MarketingRecordingMarker(long AtMs, string? Label = null);
