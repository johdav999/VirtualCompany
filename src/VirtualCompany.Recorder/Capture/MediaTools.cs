using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace VirtualCompany.Recorder.Capture;

internal sealed record MediaTools(string Ffmpeg, string Ffprobe, bool HasGraphicsCapture)
{
    public static async Task<MediaTools> LocateAsync(CancellationToken cancellationToken)
    {
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator);
        var configured = Environment.GetEnvironmentVariable("VC_RECORDER_FFMPEG_DIRECTORY");
        var candidates = string.IsNullOrWhiteSpace(configured)
            ? directories.Prepend(Path.Combine(AppContext.BaseDirectory, "media-tools"))
            : [configured];
        foreach (var directory in candidates.Where(d => Path.IsPathFullyQualified(d.Trim('"'))))
        {
            var ffmpeg = Path.Combine(directory.Trim('"'), "ffmpeg.exe");
            var ffprobe = Path.Combine(directory.Trim('"'), "ffprobe.exe");
            if (!File.Exists(ffmpeg) || !File.Exists(ffprobe)) continue;
            var result = await RunAsync(ffmpeg, ["-hide_banner", "-filters"], cancellationToken);
            if (result.ExitCode == 0)
                return new MediaTools(ffmpeg, ffprobe, result.Output.Contains(" gfxcapture ", StringComparison.Ordinal));
        }
        throw new RecorderException("media_tools_missing");
    }

    public async Task<string> EncoderAsync(CancellationToken cancellationToken)
    {
        var test = await RunAsync(Ffmpeg, ["-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=s=1920x1080",
            "-frames:v", "1", "-c:v", "h264_nvenc", "-f", "null", "-"], cancellationToken);
        return test.ExitCode == 0 ? "h264_nvenc" : "libx264";
    }

    public async Task<long> DurationAsync(string file, string stream, CancellationToken cancellationToken)
    {
        if (!File.Exists(file) || new FileInfo(file).Length < 32) return 0;
        var result = await RunAsync(Ffprobe, ["-v", "error", "-select_streams", stream,
            "-show_entries", "stream=index:format=duration", "-of", "default=noprint_wrappers=1", file], cancellationToken);
        var lines = result.Output.Split('\n');
        var duration = lines.FirstOrDefault(x => x.StartsWith("duration=", StringComparison.Ordinal));
        return result.ExitCode == 0 && lines.Any(x => x.StartsWith("index=", StringComparison.Ordinal)) &&
            duration is not null && double.TryParse(duration.AsSpan(9), CultureInfo.InvariantCulture, out var seconds) &&
            double.IsFinite(seconds) && seconds is > 0 and <= 86400
            ? (long)Math.Ceiling(seconds * 1000) : 0;
    }

    public static ProcessStartInfo Command(string executable, IEnumerable<string> arguments, bool interactive = false)
    {
        var command = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, RedirectStandardInput = interactive,
            WorkingDirectory = AppContext.BaseDirectory
        };
        foreach (var argument in arguments) command.ArgumentList.Add(argument);
        return command;
    }

    public static async Task<(int ExitCode, string Output)> RunAsync(string executable, IEnumerable<string> arguments,
        CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout ?? TimeSpan.FromSeconds(15));
        using var process = Process.Start(Command(executable, arguments)) ?? throw new RecorderException("media_tools_missing");
        var output = process.StandardOutput.ReadToEndAsync(limit.Token);
        var error = process.StandardError.ReadToEndAsync(limit.Token);
        try
        {
            await process.WaitForExitAsync(limit.Token);
            await error;
            return (process.ExitCode, await output);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new RecorderException("media_timeout");
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }
}

internal sealed class RecorderException(string code) : Exception(code)
{
    public string Code { get; } = code;
}
