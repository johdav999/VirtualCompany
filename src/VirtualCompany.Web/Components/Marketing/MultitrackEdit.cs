using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Web.Components.Marketing;

public sealed class MultitrackEdit
{
    public required CaptureMedia Asset { get; init; }
    public required string Label { get; init; }
    public int? RecordedTrack { get; init; }
    public string? TrackRole { get; init; }
    public decimal SourceSeconds { get; set; }
    public decimal PositionSeconds { get; set; }
    public decimal DurationSeconds { get; set; }
    public int Layer { get; set; }
    public double GainDb { get; set; }
    public bool Active { get; set; } = true;
    public bool Inset { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Valid =>
        SourceSeconds >= 0 && SourceSeconds <= 3600 && DurationSeconds > 0 && DurationSeconds <= 3600 &&
        SourceSeconds + DurationSeconds <= Asset.DurationUs / 1_000_000m &&
        PositionSeconds >= 0 && PositionSeconds <= 3600 && PositionSeconds + DurationSeconds <= 3600 &&
        Layer is >= 0 and <= 255 && double.IsFinite(GainDb) && GainDb is >= -96 and <= 24;

    public MediaTimelineClip Clip() => new(Asset.AssetId, Asset.Sha256, Asset.Kind, Microseconds(SourceSeconds),
        Microseconds(PositionSeconds), Microseconds(DurationSeconds), Layer, Asset.Kind == "audio" ? GainDb : null,
        Inset && Asset.Kind == "video" ? new CaptureRectangle(X,Y,Width,Height) : null);

    public bool FitsCanvas(int width,int height) => !Inset || (Asset.Kind == "video" &&
        X >= 0 && X < width && Y >= 0 && Y < height && Width >= 2 && Width <= width-X && Height >= 2 && Height <= height-Y &&
        X%2 == 0 && Y%2 == 0 && Width%2 == 0 && Height%2 == 0);

    public void ToggleInset(int width,int height)
    {
        Inset = !Inset;
        if (!Inset || Width > 0) return;
        Width = width/6*2;
        Height = height/6*2;
        X = width-Width;
        Y = height-Height;
    }

    private static long Microseconds(decimal seconds) => (long)decimal.Round(seconds * 1_000_000m);

    public static List<MultitrackEdit> FromManifest(CaptureManifest manifest, IReadOnlyList<MarketingRecordingSegment>? selections,
        Func<CaptureManifestTrack, CaptureSegment, string> label)
    {
        var ranges = selections?.Select(s => (Start:s.StartMs * 1000, End:s.EndMs * 1000)).ToList()
            ?? [(Start:0L, End:manifest.DurationUs)];
        List<MultitrackEdit> clips = [];
        long outputStart = 0;
        foreach (var range in ranges)
        {
            foreach (var (track, layer) in manifest.Tracks.Select((track, i) => (track, i)))
            {
                foreach (var segment in track.Segments)
                {
                    var start = Math.Max(segment.StartUs, range.Start);
                    var end = Math.Min(segment.StartUs + segment.DurationUs, range.End);
                    if (end <= start) continue;
                    clips.Add(new()
                    {
                        Asset = new(segment.AssetId, track.Kind, segment.Sha256, segment.SourceInUs + segment.DurationUs),
                        Label = label(track, segment),
                        RecordedTrack = layer,
                        TrackRole = track.Role,
                        SourceSeconds = (segment.SourceInUs + start - segment.StartUs) / 1_000_000m,
                        DurationSeconds = (end - start) / 1_000_000m,
                        PositionSeconds = (outputStart + start - range.Start) / 1_000_000m,
                        Layer = layer
                    });
                }
            }
            outputStart += range.End - range.Start;
        }
        return clips;
    }
}

