using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

internal static class RecordingMediaRenderer
{
    private const int FramesPerSecond = 60;
    private const long MaxWorkBytes = 4L * 1024 * 1024 * 1024;
    private const string AudioFormat = "aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=stereo";
    private const string AllowedDecoders = "h264,hevc,av1,vp8,vp9,mpeg4,mjpeg,aac,opus,vorbis,flac,mp3,mp3float,alac,pcm_s16le,pcm_s24le,pcm_s32le,pcm_f32le,pcm_f64le,pcm_u8";

    internal static async Task RenderAsync(string ffmpegPath, string ffprobePath, RecordingProcessingRequest request,
        IReadOnlyDictionary<string, string> files, string outputPath, CancellationToken ct)
    {
        var edit = request.Edit ?? throw InvalidMedia();
        var (width, height) = edit.Format switch
        {
            "landscape" => (1920, 1080),
            "portrait" => (1080, 1920),
            _ => throw InvalidMedia()
        };
        if (!Path.IsPathFullyQualified(outputPath) || File.Exists(outputPath) || edit.Cuts.Count > 64 ||
            request.Manifest.Tracks.Count is < 1 or > 16 || edit.Captions.Count > 512)
            throw InvalidMedia();

        var cuts = edit.Cuts.Count == 0 ? [new RecordingEditSegment(edit.InMs, edit.OutMs)] : edit.Cuts;
        var totalMs = cuts.Sum(cut => cut.EndMs - cut.StartMs);
        if (totalMs is <= 0 or > 3_600_000 || cuts.Any(cut => cut.StartMs < 0 || cut.EndMs > request.Manifest.DurationMs ||
                cut.EndMs - cut.StartMs < 100))
            throw InvalidMedia();

        var work = CreateWorkDirectory(Path.GetDirectoryName(outputPath)!);
        try
        {
            var sources = new List<Source>();
            foreach (var track in request.Manifest.Tracks)
            {
                if (!files.TryGetValue(track.Id, out var path) || !Path.IsPathFullyQualified(path) ||
                    !File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw InvalidMedia();
                var video = track.Kind is "screen" or "webcam";
                var demuxer = Demuxer(track.ContentType);
                var probe = await ProbeAsync(ffprobePath, work, path, demuxer, video, ct);
                var usableDuration = probe.DurationMs is long duration ? Math.Min(track.DurationMs, duration) : track.DurationMs;
                var mix = edit.Tracks.TryGetValue(track.Id, out var setting) ? setting : new RecordingTrackMix();
                sources.Add(new Source(track, path, demuxer, mix, usableDuration));
            }

            var captions = await WriteCaptionsAsync(work, edit.Captions, width, ct);
            var list = new StringBuilder("ffconcat version 1.0\n");
            long outputAtMs = 0;
            long workBytes = 0;
            for (var index = 0; index < cuts.Count; index++)
            {
                var cut = cuts[index];
                var durationMs = cut.EndMs - cut.StartMs;
                var frames = FrameAt(outputAtMs + durationMs) - FrameAt(outputAtMs);
                var piece = new Piece(index, cut.StartMs, outputAtMs, durationMs, frames);
                workBytes += await RenderPieceAsync(ffmpegPath, work, edit, sources, captions, piece, width, height,
                    MaxWorkBytes - workBytes, ct);
                list.Append("file part-").Append(index.ToString("D2", CultureInfo.InvariantCulture)).Append(".mkv\n")
                    .Append("duration ").Append(piece.Seconds).Append('\n');
                outputAtMs += durationMs;
            }

            var listPath = Path.Combine(work, "parts.ffconcat");
            await File.WriteAllTextAsync(listPath, list.ToString(), Encoding.ASCII, ct);
            var renderedPath = Path.Combine(work, "render.mp4");
            await RunAsync(ffmpegPath, work,
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-f", "concat", "-safe", "1",
                 "-protocol_whitelist", "file", "-i", "parts.ffconcat", "-map", "0:v:0", "-map", "0:a:0",
                 "-map_metadata", "-1", "-map_chapters", "-1", "-c:v", "copy", "-c:a", "aac", "-b:a", "192k",
                 "-movflags", "+faststart", "-fs", MaxWorkBytes.ToString(CultureInfo.InvariantCulture), "-n", "-f", "mp4", "render.mp4"],
                ct);
            var output = await ProbeAsync(ffprobePath, work, renderedPath, "mov", video: true, ct);
            if (output.Width != width || output.Height != height || output.DurationMs is not long renderedMs ||
                Math.Abs(renderedMs - totalMs) > 125)
                throw new IOException("Rendered recording duration or format does not match the edit.");
            ct.ThrowIfCancellationRequested();
            File.Move(renderedPath, outputPath);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            { Trace.TraceWarning("Recording render intermediates could not be removed ({0}).", exception.GetType().Name); }
        }
    }

    private static string CreateWorkDirectory(string parent)
    {
        // Windows subprocess working directories and the tools' relative caption paths must fit MAX_PATH.
        // Keep normal work under the job so the retention sweep can remove it after a host restart.
        if (OperatingSystem.IsWindows() && parent.Length > 236)
            return Directory.CreateTempSubdirectory("vc-record-").FullName;

        string work;
        do { work = Path.Combine(parent, $"r-{Guid.NewGuid():N}"[..6]); } while (Directory.Exists(work) || File.Exists(work));
        return Directory.CreateDirectory(work).FullName;
    }

    private static string ToolPath(string path)
    {
        if (!OperatingSystem.IsWindows() || path.Length < 240 || path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    private static async Task<long> RenderPieceAsync(string ffmpeg, string work, RecordingRenderEdit edit,
        IReadOnlyList<Source> sources, IReadOnlyList<Caption> captions, Piece piece, int width, int height,
        long remainingWorkBytes, CancellationToken ct)
    {
        if (remainingWorkBytes < 1024 * 1024)
            throw new IOException("The recording render exceeds the intermediate storage limit.");

        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-filter_complex_threads", "2",
            "-max_alloc", "268435456"
        };
        var graph = new List<string> { $"color=c=0x0F172A:s={width}x{height}:r={FramesPerSecond}:d={piece.Seconds}[background]" };
        var picture = "background";
        var beds = new List<string>();
        var voices = new List<string>();
        var inputIndex = 0;
        var selectedScreen = sources.Single(source => source.Track.Kind == "screen");
        AddPicture(selectedScreen, width, height, 0, 0, edit.CropX, border: false);
        if (edit.WebcamPosition != "hidden")
        {
            var insetWidth = NearestEven(width * .26);
            var insetHeight = NearestEven(insetWidth * 9.0 / 16);
            var padding = NearestEven(width * .027);
            var x = edit.WebcamPosition.EndsWith("left", StringComparison.Ordinal) ? padding : width - insetWidth - padding;
            var y = edit.WebcamPosition.StartsWith("top", StringComparison.Ordinal) ? padding : height - insetHeight - padding;
            // The preview displays the first active webcam. Later sources sit underneath it when they overlap.
            foreach (var camera in sources.Where(source => source.Track.Kind == "webcam").Reverse())
                AddPicture(camera, insetWidth, insetHeight, x, y, 50, border: true);
        }

        foreach (var source in sources.Where(source => source.Track.Kind is "appAudio" or "music" or "voiceover" or "microphone"))
        {
            if (source.Mix.Gain <= 0 || ActiveWindow(source, piece) is not { } window)
                continue;
            var index = AddInput(source, window);
            var label = $"audio{index}";
            graph.Add($"[{index}:a:0]aresample=48000,{AudioFormat},asetpts=PTS-STARTPTS," +
                $"atrim=duration={Seconds(window.DurationMs)},volume={Number(source.Mix.Gain)}," +
                $"adelay={window.DelayMs}:all=1,apad=whole_dur={piece.Seconds},atrim=duration={piece.Seconds}[{label}]");
            (source.Track.Kind is "voiceover" or "microphone" ? voices : beds).Add(label);
        }

        var audio = ComposeAudio(graph, beds, voices, edit.Duck, piece.Seconds);
        var captionIndex = 0;
        foreach (var caption in captions)
        {
            var startMs = Math.Max(0, caption.StartMs - piece.OutputAtMs);
            var endMs = Math.Min(piece.DurationMs, caption.EndMs - piece.OutputAtMs);
            if (endMs <= startMs || caption.Lines.Length == 0)
                continue;

            const int lineHeight = 75;
            var boxHeight = caption.Lines.Length * lineHeight;
            var top = (int)Math.Round(height * .94) - boxHeight;
            var active = $"enable='gte(t,{Seconds(startMs)})*lt(t,{Seconds(endMs)})'";
            var backdrop = $"captioned{captionIndex++}";
            graph.Add($"[{picture}]drawbox=x={width / 20}:y={top}:w={width * 9 / 10}:h={boxHeight}:" +
                $"color=0x0A1220@0.78:t=fill:{active}[{backdrop}]");
            picture = backdrop;
            for (var line = 0; line < caption.Lines.Length; line++)
            {
                var next = $"captioned{captionIndex++}";
                graph.Add($"[{picture}]drawtext=font=Sans:textfile={caption.Lines[line]}:expansion=none:" +
                    $"fontsize=55:fontcolor=white:x=(w-tw)/2:y={top + line * lineHeight}+({lineHeight}-th)/2:{active}[{next}]");
                picture = next;
            }
        }

        graph.Add($"[{picture}]format=yuv420p,setsar=1,trim=end_frame={piece.Frames}[video]");
        var graphFile = $"graph-{piece.Index:D2}.txt";
        var pieceFile = $"part-{piece.Index:D2}.mkv";
        await File.WriteAllTextAsync(Path.Combine(work, graphFile), string.Join(";\n", graph), Encoding.ASCII, ct);
        args.AddRange(["-/filter_complex", graphFile, "-map", "[video]", "-map", $"[{audio}]",
            "-map_metadata", "-1", "-map_chapters", "-1", "-c:v", "libx264", "-threads:v", "4", "-preset", "veryfast",
            "-profile:v", "high", "-crf", "20", "-g", "120", "-bf", "0", "-c:a", "pcm_s16le",
            "-r", FramesPerSecond.ToString(CultureInfo.InvariantCulture), "-t", piece.Seconds,
            "-fs", remainingWorkBytes.ToString(CultureInfo.InvariantCulture), "-n", "-f", "matroska", pieceFile]);
        await RunAsync(ffmpeg, work, args, ct);
        return new FileInfo(Path.Combine(work, pieceFile)).Length;

        void AddPicture(Source source, int targetWidth, int targetHeight, int x, int y, double cropPercent, bool border)
        {
            if (ActiveWindow(source, piece) is not { } window)
                return;
            var index = AddInput(source, window);
            var layer = $"picture{index}";
            var composed = $"composite{index}";
            var pad = border ? ",pad=iw+4:ih+4:2:2:color=0xDDE0E5" : "";
            graph.Add($"[{index}:v:0]fps={FramesPerSecond},scale={targetWidth}:{targetHeight}:" +
                $"force_original_aspect_ratio=increase:force_divisible_by=2:reset_sar=1," +
                $"crop={targetWidth}:{targetHeight}:x=(in_w-out_w)*{Number(cropPercent / 100)}:y=(in_h-out_h)/2" +
                $"{pad},setsar=1,setpts=PTS-STARTPTS+{Seconds(window.DelayMs)}/TB[{layer}]");
            var left = x - (border ? 2 : 0);
            var top = y - (border ? 2 : 0);
            graph.Add($"[{picture}][{layer}]overlay=x={left}:y={top}:eof_action=pass:repeatlast=0:" +
                $"enable='gte(t,{Seconds(window.DelayMs)})*lt(t,{Seconds(window.DelayMs + window.DurationMs)})'[{composed}]");
            picture = composed;
        }

        int AddInput(Source source, Window window)
        {
            AddInputOptions(args, source.Demuxer);
            args.AddRange(["-threads", "2", "-ss", Seconds(window.SourceAtMs),
                "-t", Seconds(window.DurationMs + 17), "-i", ToolPath(source.Path)]);
            return inputIndex++;
        }
    }

    private static Window? ActiveWindow(Source source, Piece piece)
    {
        if (source.Mix.Muted)
            return null;
        var cutTime = source.Mix.TimeBase == "cut";
        var reference = cutTime ? piece.OutputAtMs : piece.SourceAtMs;
        var offset = (cutTime ? 0 : source.Track.OffsetMs) + source.Mix.DelayMs;
        var local = Math.Max(0, reference - offset);
        var delay = Math.Max(0, offset - reference);
        var duration = Math.Min(piece.DurationMs - delay, source.DurationMs - local);
        return duration > 0 ? new Window(local, delay, duration) : null;
    }

    private static string ComposeAudio(List<string> graph, List<string> beds, List<string> voices, bool duck, string duration)
    {
        if (beds.Count == 0 && voices.Count == 0)
        {
            graph.Add($"anullsrc=r=48000:cl=stereo,atrim=duration={duration}[sound]");
            return "sound";
        }

        List<string> enable = [.. beds, .. voices];
        if (duck && beds.Count > 0 && voices.Count > 0)
        {
            var bed = Mix(graph, beds, "bed");
            var voice = Mix(graph, voices, "voice");
            graph.Add($"[{bed}]asplit=2[bedfloorin][bedpartin]");
            graph.Add("[bedfloorin]volume=0.25[bedfloor]");
            graph.Add("[bedpartin]volume=0.75[bedpart]");
            graph.Add($"[{voice}]asplit=2[voicemix][sidechain]");
            graph.Add("[bedpart][sidechain]sidechaincompress=threshold=0.02:ratio=20:attack=60:release=60:knee=1:detection=rms:link=maximum[ducked]");
            enable = ["bedfloor", "ducked", "voicemix"];
        }

        var mixed = Mix(graph, enable, "mix");
        graph.Add($"[{mixed}]alimiter=limit=0.98:attack=4:release=60:level=false:latency=true,atrim=duration={duration}[sound]");
        return "sound";
    }

    private static string Mix(List<string> graph, IReadOnlyList<string> labels, string output)
    {
        if (labels.Count == 1) return labels[0];
        graph.Add($"[{string.Join("][", labels)}]amix=inputs={labels.Count}:duration=longest:dropout_transition=0:normalize=0[{output}]");
        return output;
    }

    private static async Task<IReadOnlyList<Caption>> WriteCaptionsAsync(string work, IReadOnlyList<RecordingTimedText> captions,
        int width, CancellationToken ct)
    {
        var lines = new string[captions.Count][];
        for (var index = 0; index < captions.Count; index++)
        {
            // Separate literal lines avoid newline glyphs in some FFmpeg/font combinations.
            var blocks = WrapCaption(captions[index].Text, width * 84 / (100 * 55)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            lines[index] = new string[blocks.Length];
            for (var line = 0; line < blocks.Length; line++)
            {
                var name = $"c{index:D3}-{line:D2}.txt";
                lines[index][line] = name;
                await File.WriteAllTextAsync(Path.Combine(work, name), blocks[line], new UTF8Encoding(false), ct);
            }
        }

        // Flatten overlaps in editor order. Its preview displays only the first active caption.
        var boundaries = captions.SelectMany(caption => new[] { caption.StartMs, caption.EndMs }).Distinct().Order().ToArray();
        var result = new List<Caption>();
        for (var at = 0; at + 1 < boundaries.Length; at++)
        {
            for (var index = 0; index < captions.Count; index++)
            {
                if (captions[index].StartMs > boundaries[at] || captions[index].EndMs <= boundaries[at])
                    continue;
                if (result.Count > 0 && result[^1].Lines == lines[index] && result[^1].EndMs == boundaries[at])
                    result[^1] = result[^1] with { EndMs = boundaries[at + 1] };
                else result.Add(new Caption(boundaries[at], boundaries[at + 1], lines[index]));
                break;
            }
        }
        return result;
    }

    private static string WrapCaption(string text, int limit)
    {
        var clean = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
            clean.Append(Rune.IsControl(rune) || Rune.IsWhiteSpace(rune) ? " " : rune.ToString());
        var result = new StringBuilder(text.Length);
        var length = 0;
        foreach (var word in clean.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var wordLength = word.EnumerateRunes().Count();
            if (length > 0)
            {
                result.Append(length + 1 + wordLength > limit ? '\n' : ' ');
                length = length + 1 + wordLength > limit ? 0 : length + 1;
            }
            foreach (var rune in word.EnumerateRunes())
            {
                if (length == limit)
                {
                    result.Append('\n');
                    length = 0;
                }
                result.Append(rune.ToString());
                length++;
            }
        }
        return result.ToString();
    }

    private static string Demuxer(string contentType) => contentType.Split(';', 2)[0] switch
    {
        "video/mp4" or "audio/mp4" or "audio/x-m4a" => "mov",
        "video/webm" or "video/x-matroska" or "audio/webm" => "matroska",
        "audio/wav" or "audio/x-wav" => "wav",
        "audio/mpeg" => "mp3",
        "audio/ogg" => "ogg",
        "audio/flac" => "flac",
        "audio/aac" => "aac",
        _ => throw InvalidMedia()
    };

    private static void AddInputOptions(List<string> args, string demuxer)
    {
        args.AddRange(["-f", demuxer, "-protocol_whitelist", "file", "-codec_whitelist", AllowedDecoders,
            "-max_streams", "12", "-probesize", "8388608", "-analyzeduration", "5000000"]);
        if (demuxer == "mov")
            args.AddRange(["-enable_drefs", "0", "-use_absolute_path", "0"]);
    }

    private static async Task<MediaProbe> ProbeAsync(string ffprobe, string work, string path, string demuxer, bool video, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        var args = new List<string>
        {
            "-v", "error", "-max_alloc", "268435456", "-select_streams", video ? "v:0" : "a:0",
            "-show_entries", "stream=codec_name,width,height,sample_rate,channels,duration:format=duration",
            "-of", "json"
        };
        AddInputOptions(args, demuxer);
        args.Add(ToolPath(path));
        try
        {
            var output = await RunAsync(ffprobe, work, args, limit.Token);
            using var document = JsonDocument.Parse(output);
            var root = document.RootElement;
            if (!root.TryGetProperty("streams", out var streams) || streams.GetArrayLength() != 1)
                throw InvalidMedia();
            var stream = streams[0];
            var width = ReadInt(stream, "width");
            var height = ReadInt(stream, "height");
            if (video ? width is <= 0 or > 7680 || height is <= 0 or > 7680 || (long)width * height > 33_177_600 :
                ReadInt(stream, "sample_rate") is < 8_000 or > 192_000 || ReadInt(stream, "channels") is < 1 or > 8)
                throw InvalidMedia();

            var duration = ReadDuration(stream) ?? (root.TryGetProperty("format", out var format) ? ReadDuration(format) : null);
            return new MediaProbe(width, height, duration);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or IOException)
        { throw InvalidMedia(exception); }
        catch (OperationCanceledException exception) when (!ct.IsCancellationRequested)
        { throw InvalidMedia(exception); }
    }

    private static int ReadInt(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number :
            value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), CultureInfo.InvariantCulture, out number) ? number : 0;
    }

    private static long? ReadDuration(JsonElement element) =>
        element.TryGetProperty("duration", out var value) && value.ValueKind == JsonValueKind.String &&
        double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
        double.IsFinite(seconds) && seconds is > 0 and <= 86_400 ? (long)Math.Ceiling(seconds * 1000) : null;

    private static async Task<string> RunAsync(string executable, string work, IEnumerable<string> arguments, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = work, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start()) throw new IOException("The recording media tool could not start.");
        }
        catch (Win32Exception exception)
        { throw new IOException("The recording media tool could not start.", exception); }

        var stdout = ReadBoundedAsync(process.StandardOutput, 64 * 1024);
        var stderr = ReadBoundedAsync(process.StandardError, 4096);
        try
        {
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0)
                throw new IOException($"The recording media tool failed (exit {process.ExitCode}). {(await stderr).Trim()}");
            return await stdout;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
            await Task.WhenAll(stdout, stderr);
        }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader stream, int limit)
    {
        var result = new StringBuilder();
        var buffer = new char[4096];
        int next;
        while ((next = await stream.ReadAsync(buffer.AsMemory())) > 0)
            result.Append(buffer, 0, Math.Min(next, limit - result.Length));
        return result.ToString();
    }

    private static InvalidDataException InvalidMedia(Exception? inner = null) => new("Unsupported recording media or edit.", inner);
    private static int NearestEven(double value) => (int)Math.Round(value / 2) * 2;
    private static long FrameAt(long ms) => (ms * FramesPerSecond + 500) / 1000;
    private static string Seconds(long ms) => Number(ms / 1000.0);
    private static string Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private sealed record Source(MarketingRecordingTrack Track, string Path, string Demuxer, RecordingTrackMix Mix, long DurationMs);
    private sealed record Piece(int Index, long SourceAtMs, long OutputAtMs, long DurationMs, long Frames)
    {
        public string Seconds => Number((double)Frames / FramesPerSecond);
    }
    private sealed record Window(long SourceAtMs, long DelayMs, long DurationMs);
    private sealed record Caption(long StartMs, long EndMs, string[] Lines);
    private sealed record MediaProbe(int Width, int Height, long? DurationMs);
}
