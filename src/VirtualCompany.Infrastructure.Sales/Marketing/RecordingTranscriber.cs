using System.Diagnostics;
using System.Globalization;
using System.Text;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

internal static class RecordingTranscriber
{
    private const int SamplesPerMillisecond = 16;
    private const int MaximumSubtitleCharacters = 1_000_000;
    private const int MaximumDiagnosticCharacters = 8_192;
    private const string TimestampFormat = @"hh\:mm\:ss\,fff";

    internal static async Task<RecordingTranscript> TranscribeAsync(string ffmpegPath, string modelPath,
        string mediaPath, MarketingRecordingTrack track, string language, CancellationToken ct)
    {
        if (language is not ("auto" or "en" or "sv") || track.Kind is not ("microphone" or "voiceover" or "appAudio") ||
            track.DurationMs is <= 0 or > 3_600_000 || track.OffsetMs is < 0 or > 28_800_000)
            throw new InvalidDataException("Invalid transcription options.");

        // The media file belongs to the job spool. Use only its declared and validated demuxer.
        var demuxer = track.ContentType.Split(';', 2)[0] switch
        {
            "audio/wav" or "audio/x-wav" => "wav",
            "audio/webm" => "matroska",
            "audio/mp4" or "audio/x-m4a" => "mov",
            "audio/mpeg" => "mp3",
            "audio/ogg" => "ogg",
            "audio/flac" => "flac",
            "audio/aac" => "aac",
            _ => throw new InvalidDataException("Unsupported transcription format.")
        };

        ct.ThrowIfCancellationRequested();
        var model = Path.GetFullPath(modelPath);
        var filter = FormattableString.Invariant(
            $"aresample=16000,aformat=sample_fmts=flt:channel_layouts=mono,atrim=end_sample={track.DurationMs * SamplesPerMillisecond},asetpts=N/SR/TB,whisper=model={FilterValue(Path.GetFileName(model))}:language={language}:queue=15:use_gpu=0:destination=-:format=srt");
        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            WorkingDirectory = Path.GetDirectoryName(model)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        AddArguments(startInfo, [
            "-nostdin", "-hide_banner", "-loglevel", "error", "-xerror", "-abort_on", "empty_output", "-max_alloc", "67108864",
            "-filter_threads", "4", "-protocol_whitelist", "file", "-f", demuxer,
            "-probesize", "8388608", "-analyzeduration", "5000000", "-threads", "2"
        ]);
        if (demuxer == "mov")
            AddArguments(startInfo, ["-enable_drefs", "0", "-use_absolute_path", "0"]);
        AddArguments(startInfo, [
            "-i", Path.GetFullPath(mediaPath), "-map", "0:a:0", "-vn", "-sn", "-dn",
            "-af", filter, "-f", "null", "-"
        ]);

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start transcription.");
        var subtitles = ReadBoundedAsync(process.StandardOutput, MaximumSubtitleCharacters, ct);
        var errors = ReadBoundedAsync(process.StandardError, MaximumDiagnosticCharacters, ct);
        try
        {
            await process.WaitForExitAsync(ct);
            var (subtitleText, truncated) = await subtitles;
            var (diagnosticText, _) = await errors;
            // Some valid Opus streams emit a decoder probe message. Only an unsuccessful decode or a failed Whisper inference invalidates the transcript.
            if (process.ExitCode != 0 || diagnosticText.Contains("Failed to process audio with whisper.cpp", StringComparison.Ordinal) || truncated)
                throw new InvalidDataException("The selected audio could not be transcribed.");
            return ParseSubtitles(subtitleText, track);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
        }
    }

    private static void AddArguments(ProcessStartInfo startInfo, string[] arguments)
    {
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
    }

    private static RecordingTranscript ParseSubtitles(string source, MarketingRecordingTrack track)
    {
        using var reader = new StringReader(source);
        var segments = new List<RecordingTimedText>();
        var previousEnd = 0L;
        while (reader.ReadLine() is { } index)
        {
            if (string.IsNullOrWhiteSpace(index)) continue;
            if (!int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                throw new InvalidDataException("The transcription returned an invalid segment.");

            var time = reader.ReadLine();
            if (time is not { Length: 29 } || !time.AsSpan(12, 5).SequenceEqual(" --> ") ||
                !TimeSpan.TryParseExact(time.AsSpan(0, 12), TimestampFormat, CultureInfo.InvariantCulture, out var start) ||
                !TimeSpan.TryParseExact(time.AsSpan(17), TimestampFormat, CultureInfo.InvariantCulture, out var end))
                throw new InvalidDataException("The transcription returned invalid timing.");

            var text = new StringBuilder();
            while (reader.ReadLine() is { } line && !string.IsNullOrWhiteSpace(line))
            {
                if (text.Length > 0) text.Append(' ');
                text.Append(line.Trim());
            }

            // Whisper can round the end of a word across a sample boundary. Keep captions inside the source track.
            var from = Math.Max((long)start.TotalMilliseconds, previousEnd);
            var to = Math.Min((long)end.TotalMilliseconds, track.DurationMs);
            if (from >= to || text.Length == 0) continue;
            segments.Add(new(track.OffsetMs + from, track.OffsetMs + to, text.ToString()));
            previousEnd = to;
        }

        return new(string.Join(' ', segments.Select(segment => segment.Text)), segments);
    }

    // Options and filtergraphs have separate escape layers. The configured model directory is the child working directory.
    private static string FilterValue(string fileName) => Escape(Escape(fileName, "\\':"), "\\'[],;");

    private static string Escape(string value, string special)
    {
        var result = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (special.Contains(character)) result.Append('\\');
            result.Append(character);
        }
        return result.ToString();
    }

    private static async Task<(string Text, bool Truncated)> ReadBoundedAsync(StreamReader stream, int limit, CancellationToken ct)
    {
        var text = new StringBuilder();
        var buffer = new char[4_096];
        bool truncated = false;
        while (await stream.ReadAsync(buffer, ct) is var count && count != 0)
        {
            var take = Math.Min(count, limit - text.Length);
            text.Append(buffer, 0, take);
            truncated |= take != count;
        }
        return (text.ToString(), truncated);
    }
}
