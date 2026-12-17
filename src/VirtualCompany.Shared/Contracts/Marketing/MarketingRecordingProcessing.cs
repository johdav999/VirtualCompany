namespace VirtualCompany.Shared.Contracts.Marketing;

public sealed record RecordingProcessingConfiguration(bool TranscriptionEnabled, bool RenderingEnabled,
    int ChunkBytes, long MaxTrackBytes, long MaxJobBytes);

public sealed record RecordingProcessingRequest(Guid RequestId, string Operation, MarketingRecordingManifest Manifest,
    IReadOnlyList<RecordingUploadTrack> Uploads, RecordingRenderEdit? Edit = null, string? AudioTrackId = null, string? Language = null);

public sealed record RecordingUploadTrack(string Id, long Bytes);

public sealed record RecordingRenderEdit(string Format, long InMs, long OutMs,
    IReadOnlyList<RecordingEditSegment> Cuts, IReadOnlyDictionary<string, RecordingTrackMix> Tracks,
    double CropX, string WebcamPosition, bool Duck, IReadOnlyList<RecordingTimedText> Captions);

public sealed record RecordingEditSegment(long StartMs, long EndMs);
public sealed record RecordingTrackMix(double Gain = 1, long DelayMs = 0, bool Muted = false, string? TimeBase = null);
public sealed record RecordingTimedText(long StartMs, long EndMs, string Text);
public sealed record RecordingTranscript(string Text, IReadOnlyList<RecordingTimedText> Segments);

public sealed record RecordingProcessingJob(Guid Id, Guid RecordingId, string Operation, string State,
    IReadOnlyList<RecordingUploadTrack> Uploaded, DateTimeOffset ExpiresUtc,
    RecordingTranscript? Transcript = null, bool HasVideo = false, string? ErrorCode = null);
