using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Recorder.Tracks;

public sealed record CaptureDevice(string Id, string Name, string Kind);

/// <remarks>
/// OnTrackStarted runs once per source on its capture worker thread after the first sample, with the kind and offset in milliseconds.
/// AttachProcess attaches a launched source process to the recorder's lifetime before processing its output.
/// </remarks>
public sealed record TrackCaptureOptions(
    string Directory,
    string FfmpegPath,
    string FfprobePath,
    long SessionStartTimestamp,
    uint? AppProcessId = null,
    string? MicrophoneId = null,
    string? WebcamId = null,
    string? MicrophoneName = null,
    string? WebcamName = null,
    string? ApplicationName = null,
    Action<string, long>? OnTrackStarted = null,
    Action<Process>? AttachProcess = null);

public sealed record TrackCaptureFailure(string Kind, string Code);

public sealed record TrackCaptureResult(
    IReadOnlyList<MarketingRecordingTrack> Tracks,
    IReadOnlyList<TrackCaptureFailure> Failures);

public sealed class IndependentTrackCapture : IAsyncDisposable
{
    public const string AppAudio = "appAudio";
    public const string Microphone = "microphone";
    public const string Webcam = "webcam";

    private readonly CancellationTokenSource stopSignal = new();
    private readonly Task<TrackCaptureResult> completion;

    private IndependentTrackCapture(TrackCaptureOptions options)
    {
        var sources = new List<Task<TrackOutcome>>(3);
        if (options.AppProcessId is uint processId)
        {
            sources.Add(Task.Factory.StartNew(
                () => WasapiApplicationCapture.Record(options, processId, stopSignal.Token),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
        }

        if (!string.IsNullOrWhiteSpace(options.MicrophoneId))
            sources.Add(DirectShowTrackCapture.RecordAsync(options, Microphone, options.MicrophoneId, options.MicrophoneName, stopSignal.Token));

        if (!string.IsNullOrWhiteSpace(options.WebcamId))
            sources.Add(DirectShowTrackCapture.RecordAsync(options, Webcam, options.WebcamId, options.WebcamName, stopSignal.Token));

        completion = CollectAsync(sources);
    }

    public static Task<IReadOnlyList<CaptureDevice>> ListDevicesAsync(string ffmpegPath, CancellationToken ct = default)
        => DirectShowTrackCapture.ListDevicesAsync(ffmpegPath, ct);

    public static Task<IndependentTrackCapture> StartAsync(TrackCaptureOptions options, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(options.Directory);
        return Task.FromResult(new IndependentTrackCapture(options));
    }

    public Task<TrackCaptureResult> StopAsync(CancellationToken ct = default)
    {
        stopSignal.Cancel();
        return completion.WaitAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        try { await StopAsync().ConfigureAwait(false); }
        finally { stopSignal.Dispose(); }
    }

    private static async Task<TrackCaptureResult> CollectAsync(IEnumerable<Task<TrackOutcome>> sources)
    {
        var results = await Task.WhenAll(sources).ConfigureAwait(false);
        return new TrackCaptureResult(
            results.Select(source => source.Track).OfType<MarketingRecordingTrack>().ToArray(),
            results.Select(source => source.Failure).OfType<TrackCaptureFailure>().ToArray());
    }

    internal static bool IsCaptureFailure(Exception exception) => exception is IOException or UnauthorizedAccessException
        or System.ComponentModel.Win32Exception or InvalidOperationException or COMException or TimeoutException;

    internal static void NotifyStarted(TrackCaptureOptions options, string kind, long offsetMs)
    {
        try { options.OnTrackStarted?.Invoke(kind, offsetMs); }
        catch (Exception ex)
        {
            Trace.TraceWarning("Capture track {0} started but its checkpoint failed ({1}, 0x{2:X8}).", kind, ex.GetType().Name, ex.HResult);
        }
    }
}

internal sealed record TrackOutcome(MarketingRecordingTrack? Track, TrackCaptureFailure? Failure)
{
    public static TrackOutcome Failed(string kind, string code) => new(null, new TrackCaptureFailure(kind, code));
}
