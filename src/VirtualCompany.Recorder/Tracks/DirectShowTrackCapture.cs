using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Recorder.Tracks;

internal static partial class DirectShowTrackCapture
{
    [GeneratedRegex(@"^\[dshow @ [^\]]+\]\s+""(?<name>.*)"" \((?<type>[^)]+)\)$")]
    private static partial Regex DeviceLine();

    [GeneratedRegex(@"^\[dshow @ [^\]]+\]\s+Alternative name ""(?<id>.*)""$")]
    private static partial Regex AlternativeLine();

    [GeneratedRegex(@"\[Parsed_a?showinfo_[^\]]+\].*?\bpts:\s*(?<pts>-?\d+)")]
    private static partial Regex FrameTimestamp();

    internal static async Task<IReadOnlyList<CaptureDevice>> ListDevicesAsync(string ffmpegPath, CancellationToken ct)
    {
        using var process = Start(ffmpegPath, ["-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy"]);
        var errorLog = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false); }
        finally { await KillIfRunningAsync(process).ConfigureAwait(false); }

        var text = await errorLog.ConfigureAwait(false);
        if (text.Contains("Unknown input format", StringComparison.Ordinal))
            throw new InvalidOperationException("directshow_unavailable");

        return ParseDevices(text);
    }

    internal static IReadOnlyList<CaptureDevice> ParseDevices(string text)
    {
        var devices = new List<CaptureDevice>();
        string? pendingName = null;
        var pendingKinds = Array.Empty<string>();

        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            var device = DeviceLine().Match(line);
            if (device.Success)
            {
                AddPending(pendingName);
                pendingName = device.Groups["name"].Value;
                pendingKinds = device.Groups["type"].Value.Split(',', StringSplitOptions.TrimEntries);
                continue;
            }

            var alternative = AlternativeLine().Match(line);
            if (alternative.Success && pendingName is not null)
            {
                AddPending(alternative.Groups["id"].Value);
                pendingName = null;
            }
        }

        AddPending(pendingName);
        return devices.DistinctBy(device => (device.Kind, device.Id)).ToArray();

        void AddPending(string? id)
        {
            if (id is null)
                return;
            if (pendingKinds.Contains("video"))
                devices.Add(new CaptureDevice(id, pendingName!, IndependentTrackCapture.Webcam));
            if (pendingKinds.Contains("audio"))
                devices.Add(new CaptureDevice(id, pendingName!, IndependentTrackCapture.Microphone));
        }
    }

    internal static async Task<TrackOutcome> RecordAsync(
        TrackCaptureOptions options, string kind, string deviceId, string? name, CancellationToken stop)
    {
        var video = kind == IndependentTrackCapture.Webcam;
        var fileName = video ? "webcam.mp4" : "microphone.wav";
        var output = Path.Combine(options.Directory, fileName);
        var captureArgs = new List<string>
        {
            "-hide_banner", "-loglevel", "info", "-nostats", "-n", "-copyts",
            "-f", "dshow", "-rtbufsize", "128M", "-use_wallclock_as_timestamps", "1",
            "-analyzeduration", "0", "-probesize", "32", "-i", $"{(video ? "video" : "audio")}={deviceId}"
        };
        captureArgs.AddRange(video
            ? ["-map", "0:v:0", "-an", "-vf", "settb=AVTB,showinfo,setpts=PTS-STARTPTS,scale=w='min(iw,1280)':h='min(ih,720)':force_original_aspect_ratio=decrease:force_divisible_by=2",
               "-c:v", "libx264", "-threads", "2", "-preset", "veryfast", "-tune", "zerolatency",
               "-crf", "21", "-pix_fmt", "yuv420p", "-g", "30", "-fps_mode", "vfr", "-movflags", "+frag_keyframe+empty_moov+default_base_moof",
               "-f", "mp4"]
            : ["-map", "0:a:0", "-vn", "-af", "asettb=AVTB,ashowinfo,asetpts=PTS-STARTPTS,aresample=async=1000:first_pts=0",
               "-c:a", "pcm_s16le", "-rf64", "auto", "-f", "wav"]);
        captureArgs.Add(output);

        var calibration = ReadWallClock();
        var firstOffset = -1L;
        var interrupted = false;
        var started = false;
        try
        {
            if (stop.IsCancellationRequested)
                return TrackOutcome.Failed(kind, "no_samples");

            using var process = Start(options.FfmpegPath, captureArgs, interactive: true);
            started = true;
            try
            {
                options.AttachProcess?.Invoke(process);
                process.ErrorDataReceived += (_, data) =>
                {
                    if (data.Data is null || Interlocked.Read(ref firstOffset) >= 0)
                        return;

                    var match = FrameTimestamp().Match(data.Data);
                    if (!match.Success || !long.TryParse(match.Groups["pts"].Value, CultureInfo.InvariantCulture, out var unixMicroseconds))
                        return;

                    var wallClockOffsetMs = (unixMicroseconds - calibration.UnixMicroseconds) / 1000d;
                    var withinClockTolerance = Math.Abs(wallClockOffsetMs - Stopwatch.GetElapsedTime(calibration.Timestamp).TotalMilliseconds) < 10_000;
                    var offsetMs = withinClockTolerance
                        ? Stopwatch.GetElapsedTime(options.SessionStartTimestamp, calibration.Timestamp).TotalMilliseconds + wallClockOffsetMs
                        : Stopwatch.GetElapsedTime(options.SessionStartTimestamp).TotalMilliseconds;
                    var observedOffset = Math.Max(0, (long)Math.Round(offsetMs));
                    if (Interlocked.CompareExchange(ref firstOffset, observedOffset, -1) == -1)
                        IndependentTrackCapture.NotifyStarted(options, kind, observedOffset);
                };
                process.BeginErrorReadLine();

                var exit = process.WaitForExitAsync();
                if (await Task.WhenAny(exit, Task.Delay(Timeout.Infinite, stop)).ConfigureAwait(false) == exit)
                {
                    await exit.ConfigureAwait(false);
                    interrupted = !stop.IsCancellationRequested;
                }
                else
                {
                    if (!process.HasExited)
                    {
                        await process.StandardInput.WriteLineAsync("q").WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                        await process.StandardInput.FlushAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                    }

                    await exit.WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false);
                }

                interrupted |= process.ExitCode != 0;
            }
            finally { await KillIfRunningAsync(process).ConfigureAwait(false); }
        }
        catch (Exception ex) when (IndependentTrackCapture.IsCaptureFailure(ex))
        {
            Trace.TraceWarning("Capture device track {0} failed ({1}, 0x{2:X8}).", kind, ex.GetType().Name, ex.HResult);
            interrupted = true;
        }

        if (!started || !File.Exists(output))
            return TrackOutcome.Failed(kind, "device_unavailable");

        var duration = await ProbeDurationAsync(options.FfprobePath, output).ConfigureAwait(false);
        if (duration <= 0 || firstOffset < 0)
            return TrackOutcome.Failed(kind, "no_samples");

        var track = new MarketingRecordingTrack(kind, kind, name ?? kind, fileName,
            video ? "video/mp4" : "audio/wav", firstOffset, duration);
        return new TrackOutcome(track, interrupted ? new TrackCaptureFailure(kind, "interrupted") : null);
    }

    private static (long Timestamp, long UnixMicroseconds) ReadWallClock()
    {
        var before = Stopwatch.GetTimestamp();
        var utc = DateTimeOffset.UtcNow;
        var after = Stopwatch.GetTimestamp();
        return (before + (after - before) / 2, (utc.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / 10);
    }

    private static async Task<long> ProbeDurationAsync(string ffprobePath, string path)
    {
        try
        {
            using var process = Start(ffprobePath,
                ["-v", "error", "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", path], readOutput: true);
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); }
            finally { await KillIfRunningAsync(process).ConfigureAwait(false); }
            _ = await stderr.ConfigureAwait(false);
            return process.ExitCode == 0
                && double.TryParse(await stdout.ConfigureAwait(false), CultureInfo.InvariantCulture, out var seconds)
                && double.IsFinite(seconds) && seconds > 0
                ? (long)Math.Round(seconds * 1000)
                : 0;
        }
        catch (Exception ex) when (IndependentTrackCapture.IsCaptureFailure(ex))
        {
            Trace.TraceWarning("Could not read recording track duration ({0}, 0x{1:X8}).", ex.GetType().Name, ex.HResult);
            return 0;
        }
    }

    private static Process Start(string executable, IEnumerable<string> args, bool interactive = false, bool readOutput = false)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = interactive,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
            RedirectStandardOutput = readOutput,
        };
        foreach (var arg in args)
            startInfo.ArgumentList.Add(arg);
        return Process.Start(startInfo) ?? throw new InvalidOperationException("capture_process_unavailable");
    }

    private static async Task KillIfRunningAsync(Process process)
    {
        try
        {
            if (process.HasExited)
                return;
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }
        catch (InvalidOperationException) when (process.HasExited) { }
    }
}
