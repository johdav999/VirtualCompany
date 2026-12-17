using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using VirtualCompany.Recorder.Tracks;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Recorder.Capture;

internal sealed record RecordingOptions(string Title, string Mode, WindowsSource? Source, uint? AppProcessId,
    string? Microphone, string? Webcam, string ObsPassword, string Root, string ScreenLabel,
    string? AppName = null, string? MicrophoneName = null, string? WebcamName = null);

internal sealed record RecordingResult(MarketingRecordingManifest Manifest, IReadOnlyList<string> Errors);

internal sealed class RecordingSession : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly MediaTools tools;
    private readonly RecordingOptions options;
    private readonly List<MarketingRecordingMarker> markers = [];
    private readonly object manifestSync = new();
    private readonly System.Collections.Concurrent.ConcurrentBag<SafeFileHandle> trackJobs = [];
    private long epoch;
    private long screenOffset;
    private GraphicsCapture? graphics;
    private ObsCapture? obs;
    private ObsCapture? obsPreview;
    private byte[]? lastObsPicture;
    private IndependentTrackCapture? tracks;
    private MarketingRecordingManifest manifest;
    private RecordingResult? final;
    private bool readingObsPreview;
    private bool obsPreviewClosed;

    private RecordingSession(MediaTools tools, RecordingOptions options, Guid id)
    {
        this.tools = tools;
        this.options = options;
        Folder = Path.Combine(options.Root, $"{DateTime.Now:yyyyMMdd-HHmmss}-{id:N}");
        manifest = new MarketingRecordingManifest(MarketingRecordingManifest.CurrentSchemaVersion, id, options.Title,
            options.Mode, DateTimeOffset.UtcNow, 0, "recording", [], []);
    }

    public string Folder { get; }
    public TimeSpan Elapsed => Stopwatch.GetElapsedTime(epoch);
    public bool SourceEnded => graphics?.Ended == true || options is { Mode: "windows", Source: { } source } && !WindowsSources.IsWindow(source.Handle);
    public bool LowDisk => AvailableSpace(Folder) < 512L * 1024 * 1024;
    private string ScreenFile => Path.Combine(Folder, "screen.mp4");

    public async Task<byte[]?> ReadPreviewAsync(CancellationToken cancellationToken)
    {
        if (graphics is not null) return graphics.PreviewFrame;
        if (obs?.IsRecording != true || obsPreviewClosed) return null;
        if (readingObsPreview) return lastObsPicture;
        readingObsPreview = true;
        try
        {
            // Preview cancellation cannot interrupt a request on the recording control connection.
            if (obsPreview is null)
            {
                var connection = await ObsCapture.ConnectAsync(options.ObsPassword, cancellationToken, previewOnly: true);
                if (obsPreviewClosed)
                {
                    await connection.DisposeAsync();
                    return null;
                }
                obsPreview = connection;
            }
            var picture = await obsPreview.ReadPictureAsync(cancellationToken);
            return obsPreviewClosed ? null : lastObsPicture = picture;
        }
        catch (Exception ex) when (ex is RecorderException or FormatException or KeyNotFoundException or OperationCanceledException)
        {
            await CloseObsPreviewAsync();
            return null;
        }
        finally { readingObsPreview = false; }
    }

    private async ValueTask CloseObsPreviewAsync()
    {
        var connection = obsPreview;
        obsPreview = null;
        lastObsPicture = null;
        if (connection is not null) await connection.DisposeAsync();
    }

    public static async Task<RecordingSession> StartAsync(MediaTools tools, RecordingOptions options, CancellationToken cancellationToken)
    {
        if (options.Mode is not ("windows" or "monitor" or "obs")) throw new RecorderException("source_missing");
        if (options.Mode != "obs" && (options.Source is null || options.Source.Handle == 0)) throw new RecorderException("source_missing");
        if (options.Mode != "obs" && !tools.HasGraphicsCapture) throw new RecorderException("graphics_filter_missing");
        if (options.AppProcessId.HasValue && !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
            throw new RecorderException("app_audio_unsupported");
        if (AvailableSpace(options.Root) < 1024L * 1024 * 1024) throw new RecorderException("disk_low");

        var session = new RecordingSession(tools, options, Guid.NewGuid());
        if (options.Mode == "obs")
            session.obs = await ObsCapture.ConnectAsync(options.ObsPassword, cancellationToken);
        try
        {
            var encoder = session.obs is null ? await tools.EncoderAsync(cancellationToken) : string.Empty;
            Directory.CreateDirectory(session.Folder);
            session.manifest = session.manifest with { StartedUtc = DateTimeOffset.UtcNow };
            session.Persist();
            session.epoch = Stopwatch.GetTimestamp();
            if (session.obs is null)
                session.graphics = GraphicsCapture.Start(tools, options.Source!, options.Mode, encoder, session.ScreenFile, session.epoch);
            var trackOptions = new TrackCaptureOptions(session.Folder, tools.Ffmpeg, tools.Ffprobe, session.epoch,
                options.AppProcessId, options.Microphone, options.Webcam, options.MicrophoneName, options.WebcamName, options.AppName,
                session.CheckpointTrack, process => session.trackJobs.Add(CaptureProcessJob.Attach(process)));
            if (session.obs is not null)
                await session.obs.StartAsync(session.epoch, cancellationToken);
            session.tracks = await IndependentTrackCapture.StartAsync(trackOptions, cancellationToken);
            session.screenOffset = session.graphics is null ? session.obs!.OffsetMs :
                await session.graphics.FirstFrame.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            session.CheckpointTrack(session.ScreenTrack(0));
            return session;
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    public long Mark()
    {
        if (final is not null || markers.Count >= 1000) throw new RecorderException("marker_limit");
        var marker = new MarketingRecordingMarker((long)Elapsed.TotalMilliseconds);
        lock (manifestSync)
        {
            markers.Add(marker);
            manifest = manifest with { DurationMs = marker.AtMs, Markers = markers.ToArray() };
            Persist();
        }
        return marker.AtMs;
    }

    public async Task<RecordingResult> StopAsync(string? reason = null)
    {
        if (final is not null) return final;
        obsPreviewClosed = true;
        await CloseObsPreviewAsync();
        var stopAtMs = epoch == 0 ? 0 : (long)Elapsed.TotalMilliseconds;
        var errors = new List<string>();
        if (reason is not null) errors.Add(reason);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var audioAndCamera = tracks?.StopAsync(limit.Token);
        try
        {
            if (graphics is not null && !await graphics.StopAsync()) errors.Add("graphics_interrupted");
            if (obs?.IsRecording == true)
            {
                var input = await obs.StopAsync(limit.Token);
                await using var completedOutput = await ObsCapture.WaitForOutputAsync(input, limit.Token);
                var importTimeout = TimeSpan.FromMinutes(Math.Clamp(2 + stopAtMs / 120_000, 2, 20));
                var result = await MediaTools.RunAsync(tools.Ffmpeg, ["-hide_banner", "-v", "error", "-nostdin",
                    "-protocol_whitelist", "file", "-i", input, "-map", "0:v:0", "-c:v", "copy", "-an",
                    "-movflags", "+faststart", "-n", ScreenFile], CancellationToken.None, importTimeout);
                if (result.ExitCode != 0) errors.Add("obs_remux_failed");
            }
        }
        catch (RecorderException exception) { errors.Add(exception.Code); }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or InvalidOperationException)
        { errors.Add("graphics_interrupted"); }

        var completed = new List<MarketingRecordingTrack>();
        try
        {
            var videoDuration = await tools.DurationAsync(ScreenFile, "v:0", CancellationToken.None);
            if (videoDuration > 0)
            {
                completed.Add(ScreenTrack(videoDuration));
                if (options.Mode == "obs" && stopAtMs - screenOffset - videoDuration > 2000)
                    errors.Add("obs_short_picture");
            }
            else errors.Add("graphics_no_frames");
        }
        catch (RecorderException exception) { errors.Add(exception.Code); }

        if (audioAndCamera is not null)
        {
            try
            {
                var result = await audioAndCamera;
                completed.AddRange(result.Tracks.Select(track => track with { Name = DisplayName(track.Name) }));
                errors.AddRange(result.Failures.Select(x => x.Kind + "_failed"));
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException or InvalidOperationException)
            { errors.Add("tracks_interrupted"); }
        }
        var duration = completed.Count == 0 ? 0 : completed.Max(x => x.OffsetMs + x.DurationMs);
        manifest = manifest with { State = errors.Count == 0 ? "completed" : "partial", DurationMs = duration,
            Tracks = completed, Markers = markers.Where(x => x.AtMs <= duration).ToArray() };
        Persist();
        return final = new RecordingResult(manifest, errors);
    }

    public static async Task<int> RecoverAsync(MediaTools tools, string root, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(root)) return 0;
        var count = 0;
        foreach (var folder in Directory.EnumerateDirectories(root).OrderByDescending(Path.GetFileName).Take(100))
        {
            if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) continue;
            var file = Path.Combine(folder, "manifest.json");
            var screen = Path.Combine(folder, "screen.mp4");
            if (!File.Exists(file) || !File.Exists(screen) || new FileInfo(file).Length > 2 * 1024 * 1024 ||
                File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint) || File.GetAttributes(screen).HasFlag(FileAttributes.ReparsePoint)) continue;
            MarketingRecordingManifest? draft;
            try { draft = JsonSerializer.Deserialize<MarketingRecordingManifest>(await File.ReadAllTextAsync(file, cancellationToken), Json); }
            catch (JsonException) { continue; }
            if (draft is not { SchemaVersion: MarketingRecordingManifest.CurrentSchemaVersion, State: "recording" }) continue;
            var duration = await tools.DurationAsync(screen, "v:0", cancellationToken);
            if (duration == 0) continue;
            var previous = draft.Tracks?.FirstOrDefault(t => t.Kind == "screen");
            var track = new MarketingRecordingTrack("screen", "screen", DisplayName(previous?.Name ?? draft.Title),
                "screen.mp4", "video/mp4", Math.Max(previous?.OffsetMs ?? 0, 0), duration);
            var recovered = new List<MarketingRecordingTrack> { track };
            foreach (var source in draft.Tracks?.Where(t => t.Kind != "screen").DistinctBy(t => t.Kind) ?? [])
            {
                var canonical = IndependentFile(source.Kind, source.Name, source.OffsetMs);
                if (canonical is null || source.OffsetMs is < 0 or > 86_400_000) continue;
                var media = Path.Combine(folder, canonical.FileName);
                if (!File.Exists(media) || File.GetAttributes(media).HasFlag(FileAttributes.ReparsePoint)) continue;
                var mediaDuration = await tools.DurationAsync(media, source.Kind == "webcam" ? "v:0" : "a:0", cancellationToken);
                if (mediaDuration > 0) recovered.Add(canonical with { DurationMs = mediaDuration });
            }
            var end = recovered.Max(t => t.OffsetMs + t.DurationMs);
            WriteManifest(folder, draft with { State = "partial", DurationMs = end, Tracks = recovered,
                Markers = draft.Markers?.Where(x => x.AtMs >= 0 && x.AtMs <= end).ToArray() ?? [] });
            count++;
        }
        return count;
    }

    private MarketingRecordingTrack ScreenTrack(long duration) => new("screen", "screen", DisplayName(options.Source?.Name ?? options.ScreenLabel),
        "screen.mp4", "video/mp4", screenOffset, duration);

    private void CheckpointTrack(string kind, long offset)
    {
        var name = kind switch { "appAudio" => options.AppName, "webcam" => options.WebcamName, _ => options.MicrophoneName };
        var track = IndependentFile(kind, name ?? kind, offset);
        if (track is not null) CheckpointTrack(track);
    }

    private void CheckpointTrack(MarketingRecordingTrack track)
    {
        lock (manifestSync)
        {
            manifest = manifest with { Tracks = manifest.Tracks.Append(track).ToArray() };
            Persist();
        }
    }

    private static MarketingRecordingTrack? IndependentFile(string kind, string name, long offset) => kind switch
    {
        "appAudio" => new(kind, kind, DisplayName(name), "app-audio.wav", "audio/wav", offset, 0),
        "microphone" => new(kind, kind, DisplayName(name), "microphone.wav", "audio/wav", offset, 0),
        "webcam" => new(kind, kind, DisplayName(name), "webcam.mp4", "video/mp4", offset, 0),
        _ => null
    };

    private static string DisplayName(string value) => value[..Math.Min(value.Length, 240)];

    public static long AvailableSpace(string path) => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace;

    private void Persist() => WriteManifest(Folder, manifest);

    private static void WriteManifest(string folder, MarketingRecordingManifest value)
    {
        var path = Path.Combine(folder, "manifest.json");
        var pending = path + ".new";
        using (var stream = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, value, Json);
            stream.Flush(flushToDisk: true);
        }
        File.Move(pending, path, overwrite: true);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (final is null && Directory.Exists(Folder)) await StopAsync("recording_interrupted");
        }
        finally
        {
            if (graphics is not null) await graphics.DisposeAsync();
            if (obs is not null) await obs.DisposeAsync();
            try { if (tracks is not null) await tracks.DisposeAsync(); }
            finally { foreach (var job in trackJobs) job.Dispose(); }
        }
    }
}
