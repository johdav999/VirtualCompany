using System.Diagnostics;
using System.Globalization;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace VirtualCompany.Recorder.Capture;

internal sealed class GraphicsCapture : IAsyncDisposable
{
    private readonly Process process;
    private readonly SafeFileHandle job;
    private readonly Task progress;
    private readonly Task preview;
    private readonly TaskCompletionSource<long> firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int stopped;
    private byte[]? previewFrame;

    private GraphicsCapture(Process process, SafeFileHandle job, long epoch, string diagnosticPath)
    {
        this.process = process;
        this.job = job;
        progress = ReadProgressAsync(epoch, diagnosticPath);
        preview = ReadPreviewAsync();
    }

    public Task<long> FirstFrame => firstFrame.Task;
    public bool Ended => process.HasExited;
    public byte[]? PreviewFrame => Ended ? null : Volatile.Read(ref previewFrame);

    public static GraphicsCapture Start(MediaTools tools, WindowsSource source, string mode, string encoder, string file, long epoch)
    {
        if (!tools.HasGraphicsCapture) throw new RecorderException("graphics_filter_missing");
        if (mode == "windows" && !WindowsSources.IsWindow(source.Handle)) throw new RecorderException("source_missing");
        var handleType = mode == "monitor" ? "hmonitor" : "hwnd";
        var handle = unchecked((ulong)source.Handle.ToInt64()).ToString(CultureInfo.InvariantCulture);
        var input = $"gfxcapture={handleType}={handle}:max_framerate=60:width=1920:height=1080:resize_mode=scale_aspect:display_border=1";
        var arguments = new List<string> { "-hide_banner", "-loglevel", "warning", "-stats_period", "0.10",
            "-progress", "pipe:2", "-f", "lavfi", "-i", input,
            "-filter_complex", "[0:v]hwdownload,format=bgra,split=2[record][preview];[record]format=yuv420p[picture];[preview]fps=4,scale=640:-2[thumbnail]",
            "-map", "[picture]", "-an", "-fps_mode", "vfr", "-c:v", encoder };
        arguments.AddRange(encoder == "h264_nvenc"
            ? ["-preset", "p3", "-tune", "ll", "-rc", "vbr", "-cq", "20", "-b:v", "0", "-bf", "0"]
            : ["-preset", "ultrafast", "-tune", "zerolatency", "-crf", "20"]);
        arguments.AddRange(["-g", "60", "-movflags", "+empty_moov+default_base_moof+frag_keyframe",
            "-frag_duration", "1000000", "-flush_packets", "1", "-n", file]);
        arguments.AddRange(["-map", "[thumbnail]", "-an", "-c:v", "mjpeg", "-threads:v", "1", "-q:v", "6", "-f", "image2pipe", "pipe:1"]);
        var process = Process.Start(MediaTools.Command(tools.Ffmpeg, arguments, interactive: true))
            ?? throw new RecorderException("graphics_start_failed");
        try { return new GraphicsCapture(process, CaptureProcessJob.Attach(process), epoch, Path.ChangeExtension(file, ".log")); }
        catch { process.Dispose(); throw; }
    }

    private async Task ReadProgressAsync(long epoch, string diagnosticPath)
    {
        const int maxLines = 200;
        StreamWriter? log = null;
        try { log = new StreamWriter(new FileStream(diagnosticPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        try
        {
            var count = 0;
            while (await process.StandardError.ReadLineAsync() is { } line)
            {
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line.AsSpan(12), out var us) && us > 0)
                    firstFrame.TrySetResult(Math.Max(0, (long)Stopwatch.GetElapsedTime(epoch).TotalMilliseconds - us / 1000));
                else if (line.StartsWith('[') && log is not null && count++ < maxLines)
                {
                    try { await log.WriteLineAsync(line.AsMemory(0, Math.Min(500, line.Length))); }
                    catch (IOException) { count = maxLines; }
                }
            }
        }
        finally
        {
            firstFrame.TrySetException(new RecorderException("graphics_no_frames"));
            if (log is not null)
            {
                try { await log.DisposeAsync(); }
                catch (IOException) { }
            }
        }
    }

    private async Task ReadPreviewAsync()
    {
        var buffer = new byte[8192];
        using var frame = new MemoryStream();
        var source = process.StandardOutput.BaseStream;
        var previous = 0;
        int count;
        while ((count = await source.ReadAsync(buffer)) > 0)
        {
            for (var index = 0; index < count; index++)
            {
                var value = buffer[index];
                if (previous == 0xff && value == 0xd8)
                {
                    frame.SetLength(0);
                    frame.WriteByte(0xff);
                }
                if (frame.Length > 0)
                {
                    frame.WriteByte(value);
                    if (frame.Length > 256 * 1024) frame.SetLength(0);
                    else if (previous == 0xff && value == 0xd9)
                    {
                        Volatile.Write(ref previewFrame, frame.ToArray());
                        frame.SetLength(0);
                    }
                }
                previous = value;
            }
        }
    }

    public async Task<bool> StopAsync()
    {
        if (Interlocked.Exchange(ref stopped, 1) != 0) return process.HasExited && process.ExitCode == 0;
        try
        {
            if (!process.HasExited)
            {
                await process.StandardInput.WriteLineAsync("q");
                await process.StandardInput.FlushAsync();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            }
            await Task.WhenAll(progress, preview);
            return process.ExitCode == 0;
        }
        catch (IOException) { return false; }
        catch (TimeoutException) { return false; }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { await StopAsync(); }
        finally { job.Dispose(); process.Dispose(); }
    }
}
