using VirtualCompany.Application.Marketing;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

internal static class RecordingProcessingValidation
{
    private static readonly string[] AudioKinds = ["microphone", "voiceover", "appAudio", "music"];
    private static readonly string[] AudioFormats = ["audio/wav", "audio/x-wav", "audio/webm", "audio/mp4", "audio/x-m4a", "audio/mpeg", "audio/ogg", "audio/flac", "audio/aac"];
    private static readonly string[] VideoFormats = ["video/mp4", "video/webm", "video/x-matroska"];

    internal static void Validate(RecordingProcessingRequest request, RecordingProcessingConfiguration limits)
    {
        if (request.RequestId == Guid.Empty || request.Operation is not ("transcribe" or "render") ||
            request.Manifest is not { SchemaVersion: 1, DurationMs: > 0 and <= 28_800_000, Tracks.Count: > 0 and <= 16,
                Markers.Count: <= 1000, State: "completed" or "partial" } manifest || manifest.Id == Guid.Empty ||
            !Text(manifest.Title, 200) || manifest.CaptureMode is not ("browser" or "windows" or "monitor" or "obs") ||
            request.Uploads is not { Count: > 0 and <= 16 })
            throw Invalid();

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var track in manifest.Tracks)
        {
            if (track is null || !ValidId(track.Id) || !ids.Add(track.Id) || !Text(track.Name, 240) ||
                !Text(track.ContentType, 120) || !Text(track.FileName, 180) || track.FileName.IndexOfAny(['/', '\\', '\0']) >= 0 ||
                track.OffsetMs < 0 || track.OffsetMs >= manifest.DurationMs ||
                track.DurationMs is <= 0 or > 28_800_000)
                throw Invalid();
            var mime = track.ContentType.Split(';', 2)[0];
            if (track.Kind is "screen" or "webcam" ? !VideoFormats.Contains(mime) :
                !AudioKinds.Contains(track.Kind) || !AudioFormats.Contains(mime)) throw Invalid();
        }
        if (manifest.Tracks.Count(track => track.Kind == "screen") != 1 ||
            manifest.Markers.Any(marker => marker is null || marker.AtMs < 0 || marker.AtMs > manifest.DurationMs || marker.Label?.Length > 200))
            throw Invalid();

        var uploadIds = new HashSet<string>(StringComparer.Ordinal);
        long total = 0;
        foreach (var upload in request.Uploads)
        {
            if (upload is null || !ids.Contains(upload.Id) || !uploadIds.Add(upload.Id) || upload.Bytes <= 0) throw Invalid();
            if (upload.Bytes > limits.MaxTrackBytes || upload.Bytes > limits.MaxJobBytes - total) throw new RecordingProcessingException("too_large");
            total += upload.Bytes;
        }

        if (request.Operation == "transcribe")
        {
            if (request.Edit is not null || request.Language is not ("auto" or "en" or "sv") ||
                request.AudioTrackId is null || !uploadIds.SetEquals([request.AudioTrackId]) ||
                !manifest.Tracks.Any(track => track.Id == request.AudioTrackId &&
                    track.Kind is "microphone" or "voiceover" or "appAudio" && track.DurationMs <= 3_600_000)) throw Invalid();
        }
        else
        {
            if (request.AudioTrackId is not null || request.Language is not null || !uploadIds.SetEquals(ids)) throw Invalid();
            ValidateEdit(request.Edit, manifest.DurationMs, ids);
        }
    }

    private static void ValidateEdit(RecordingRenderEdit? edit, long durationMs, HashSet<string> ids)
    {
        if (edit is null || edit.Format is not ("landscape" or "portrait") ||
            edit.InMs < 0 || edit.OutMs > durationMs || edit.OutMs <= edit.InMs || edit.OutMs - edit.InMs < 100 ||
            edit.Cuts is not { Count: <= 64 } || edit.Captions is not { Count: <= 512 } || edit.Tracks is not { Count: <= 16 } ||
            !double.IsFinite(edit.CropX) || edit.CropX is < 0 or > 100 ||
            edit.WebcamPosition is not ("top-left" or "top-right" or "bottom-left" or "bottom-right" or "hidden")) throw Invalid();
        if (edit.Tracks.Any(pair => !ids.Contains(pair.Key) || pair.Value is not { } mix ||
            !double.IsFinite(mix.Gain) || mix.Gain is < 0 or > 1 || mix.DelayMs is < -30_000 or > 30_000 ||
            mix.TimeBase is not (null or "source" or "cut"))) throw Invalid();

        long duration = edit.OutMs - edit.InMs;
        if (edit.Cuts.Count > 0)
        {
            if (edit.Cuts.Any(cut => cut is null || cut.StartMs < edit.InMs || cut.EndMs > edit.OutMs ||
                cut.EndMs <= cut.StartMs || cut.EndMs - cut.StartMs < 100)) throw Invalid();
            var previousEnd = edit.InMs;
            duration = 0;
            foreach (var cut in edit.Cuts.OrderBy(cut => cut.StartMs))
            {
                if (cut.StartMs < previousEnd) throw Invalid();
                previousEnd = cut.EndMs;
                duration += cut.EndMs - cut.StartMs;
            }
        }
        if (duration > 3_600_000 || edit.Captions.Any(caption => caption is null || !Text(caption.Text, 300) ||
            caption.StartMs < 0 || caption.EndMs > duration || caption.EndMs <= caption.StartMs)) throw Invalid();
    }

    internal static bool ValidId(string? value) => value is { Length: > 0 and <= 70 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private static bool Text(string? value, int maxLength) => !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength;
    private static RecordingProcessingException Invalid() => new("invalid_request");
}
