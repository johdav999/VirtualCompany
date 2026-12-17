using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

public sealed partial class MarketingRecordingAdviceService(IAgentReasoningGateway reasoning,
    IMarketingAgentAccessGuard access, ILogger<MarketingRecordingAdviceService> logger) : IMarketingRecordingAdviceService
{
    private const string SchemaVersion = "1.0.0";
    private const int MaxFrameBytes = 131_072;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<MarketingRecordingPlan> PlanAsync(Guid companyId, Guid agentId, Guid actorUserId,
        MarketingRecordingPlanRequest request, CancellationToken ct)
    {
        await access.RequireActiveMarketingAgentAsync(companyId, agentId, ct);
        ValidateBrief(request.Brief, request.DurationSeconds, request.Format);

        var source = new AgentAiSource("brief", "recording_brief", "Requested video", request.Brief.Trim());
        var result = await RunAsync(companyId, agentId, actorUserId, AgentCapabilityIds.MarketingPlanning,
            "recording-shot-list", PlanSchema, [source], [],
            $"Draft a recording shot list for a {request.DurationSeconds}-second {request.Format} cut. " +
            $"Narration requested: {request.Narration}. Specify actions someone can perform while recording and allocate the runtime across shots. " +
            "Use the brief as creative input. Do not invent product claims or rely on shots outside the requested subject.", ct);

        var shots = Read<MarketingRecordingShot[]>(result, "shots");
        if (shots.Length is < 1 or > 8 || shots.Any(shot => shot is null ||
            !TextWithin(shot.Title, 120) || !TextWithin(shot.Direction, 330) || shot.DurationSeconds is < 1 or > 180) ||
            shots.Sum(shot => shot.DurationSeconds) != request.DurationSeconds)
            throw Unusable(result.RunId);

        // Keep landscape capture originals suitable for both aspect ratios.
        var preset = new MarketingRecordingPreset(request.DurationSeconds, request.Format, request.Narration, 1920, 1080, 60);
        return new(result.RunId, Summary(result), preset, shots);
    }

    public async Task<MarketingRecordingCut> RecommendCutAsync(Guid companyId, Guid agentId, Guid actorUserId,
        MarketingRecordingCutRequest request, CancellationToken ct)
    {
        await access.RequireActiveMarketingAgentAsync(companyId, agentId, ct);
        ValidateBrief(request.Brief, request.TargetDurationSeconds, request.Format);
        if (request.RecordingId == Guid.Empty || request.DurationMs is < 500 or > 14_400_000 ||
            request.Transcript?.Length > 4_500 || request.Markers is not { Count: <= 64 } ||
            request.Markers.Any(marker => marker is null || marker.AtMs < 0 || marker.AtMs > request.DurationMs || marker.Label?.Length > 100) ||
            request.Frames?.Count > 6 || request.NarrationLanguage is not (null or "en" or "sv" or "fr" or "es"))
            throw new MarketingRecordingAdviceException(MarketingRecordingAdviceException.InvalidInput);

        var targetMs = Math.Min(request.DurationMs, request.TargetDurationSeconds * 1_000L);
        var sources = new List<AgentAiSource>
        {
            new("brief", "recording_brief", "Requested video", request.Brief.Trim()),
            new("timeline", "recording_timeline", "Recording timeline", $"Duration {request.DurationMs} ms; requested cut {targetMs} ms.")
        };
        foreach (var group in request.Markers.OrderBy(marker => marker.AtMs).Chunk(6).Select((markers, index) => (markers, index)))
            sources.Add(new($"markers-{group.index + 1}", "recording_markers", "User markers", JsonSerializer.Serialize(group.markers, JsonOptions)));
        if (!string.IsNullOrWhiteSpace(request.Transcript))
            sources.Add(new("transcript", "recording_transcript", "User-supplied transcript", request.Transcript.Trim()));

        var images = new List<AgentAiPreviewImage>();
        foreach (var frame in request.Frames ?? [])
        {
            if (frame is null || frame.AtMs < 0 || frame.AtMs > request.DurationMs || !TryReadPreview(frame.JpegBase64, out var bytes))
                throw new MarketingRecordingAdviceException(MarketingRecordingAdviceException.InvalidInput);

            var sourceId = $"frame-{images.Count + 1}";
            sources.Add(new(sourceId, "recording_preview_frame", "Sampled frame", $"Frame sampled at source time {frame.AtMs} ms."));
            images.Add(new(sourceId, bytes));
        }

        var hasTimedEvidence = request.Markers.Count > 0 || images.Count > 0;
        if (!hasTimedEvidence)
            throw new MarketingRecordingAdviceException(MarketingRecordingAdviceException.InvalidInput);

        var result = await RunAsync(companyId, agentId, actorUserId, AgentCapabilityIds.MarketingContentAdvice,
            "recording-cut", CutSchema, sources, images,
            $"Propose an editable {request.Format} draft cut of up to {targetMs} milliseconds. " +
            "Use markers and any supplied low-resolution frames to select and explain the segments. Use transcript text if useful, " +
            "but do not invent dialogue, game details, or product claims. A snapshot only shows its own instant. " +
            "All clip start and end times are source milliseconds. List clips in preferred edit order, without reusing overlapping source intervals. " +
            "Provide optional original narration as a readable script when requested in the brief, or empty narrationScript. " +
            (request.NarrationLanguage is { } language ? $"Use {language} for the narrationScript, irrespective of the interface language. " : "") +
            "Provide optional short captions timed in concatenated cut milliseconds from zero, without overlap. " +
            "Use the caption text as on-screen editorial copy, and quote captured speech only when supported by the transcript.", ct);

        var segments = Read<MarketingRecordingSegment[]>(result, "segments");
        var captions = Read<MarketingRecordingCaption[]>(result, "captions");
        var script = Read<string>(result, "narrationScript");
        if (segments.Length is < 1 or > 12 || segments.Any(segment => segment is null ||
            !ValidRange(segment.StartMs, segment.EndMs, request.DurationMs) || !TextWithin(segment.Reason, 240)) ||
            HasOverlap(segments.Select(segment => (segment.StartMs, segment.EndMs))))
            throw Unusable(result.RunId);

        var duration = segments.Sum(segment => segment.EndMs - segment.StartMs);
        if (duration > targetMs || script.Length > 2_500 || captions.Length > 24 || captions.Any(caption => caption is null ||
            !ValidRange(caption.StartMs, caption.EndMs, duration) || !TextWithin(caption.Text, 160)) ||
            HasOverlap(captions.Select(caption => (caption.StartMs, caption.EndMs))))
            throw Unusable(result.RunId);

        return new(result.RunId, Summary(result), request.Format, segments, script,
            captions.OrderBy(caption => caption.StartMs).ToArray());
    }

    private async Task<AgentReasoningResult> RunAsync(Guid companyId, Guid agentId, Guid actorUserId,
        string capability, string prompt, JsonObject schema, IReadOnlyList<AgentAiSource> sources,
        IReadOnlyList<AgentAiPreviewImage> images, string instruction, CancellationToken ct)
    {
        var language = CultureInfo.CurrentUICulture.Name is { Length: > 0 } locale ? locale : "en-US";
        var result = await reasoning.ReasonAsync(new AgentReasoningRequest(companyId, agentId, capability, "1.0.0",
            prompt, SchemaVersion, instruction + $" Write the user-facing result in {language}. Return a draft only. Do not execute actions.",
            sources, [], [], actorUserId, StructuredResultSchema: schema, PreviewImages: images, RetainStructuredSummary: false), ct);
        if (result.Status == AgentAiRunStatuses.Failed)
        {
            var code = result.FailureCode is "invalid_provider_json" or "invalid_structured_result" or "structured_result_too_large"
                ? MarketingRecordingAdviceException.UnusableDraft : MarketingRecordingAdviceException.ModelUnavailable;
            throw new MarketingRecordingAdviceException(code);
        }
        if (result.Status != AgentAiRunStatuses.Completed || result.ResultVersion != SchemaVersion || result.StructuredResult is null)
            throw Unusable(result.RunId);
        return result;
    }

    private static void ValidateBrief(string? brief, int seconds, string? format)
    {
        if (!TextWithin(brief, 2_000) || seconds is < 5 or > 180 || format is not ("landscape" or "portrait"))
            throw new MarketingRecordingAdviceException(MarketingRecordingAdviceException.InvalidInput);
    }

    private static bool TextWithin(string? text, int limit) => !string.IsNullOrWhiteSpace(text) && text.Length <= limit;
    private static bool ValidRange(long start, long end, long limit) => start >= 0 && end > start && end <= limit;

    private static bool HasOverlap(IEnumerable<(long Start, long End)> ranges)
    {
        long previousEnd = 0;
        foreach (var (start, end) in ranges.OrderBy(range => range.Start))
        {
            if (start < previousEnd)
                return true;
            previousEnd = end;
        }
        return false;
    }

    private T Read<T>(AgentReasoningResult result, string property) where T : class
    {
        try { return result.StructuredResult?[property]?.Deserialize<T>(JsonOptions) ?? throw Unusable(result.RunId); }
        catch (JsonException) { throw Unusable(result.RunId); }
    }

    private string Summary(AgentReasoningResult result) => TextWithin(result.Summary, 500)
        ? result.Summary : throw Unusable(result.RunId);

    private MarketingRecordingAdviceException Unusable(Guid runId)
    {
        logger.LogInformation("Recording advice failed deterministic output checks for reasoning run {RunId}.", runId);
        return new(MarketingRecordingAdviceException.UnusableDraft);
    }

    private static bool TryReadPreview(string? encoded, out byte[] bytes)
    {
        bytes = [];
        if (encoded is null || encoded.Length is < 4 or > 174_764)
            return false;

        try { bytes = Convert.FromBase64String(encoded); }
        catch (FormatException) { return false; }
        if (bytes.Length is < 12 or > MaxFrameBytes || bytes[0] != 0xff || bytes[1] != 0xd8 ||
            bytes[^2] != 0xff || bytes[^1] != 0xd9)
            return false;

        // Check the JPEG frame header without decoding or allocating its pixel buffer.
        for (var offset = 2; offset + 3 < bytes.Length;)
        {
            if (bytes[offset++] != 0xff)
                return false;
            while (offset < bytes.Length && bytes[offset] == 0xff)
                offset++;
            if (offset > bytes.Length - 3)
                return false;
            var marker = bytes[offset++];
            var segmentLength = (bytes[offset] << 8) | bytes[offset + 1];
            if (segmentLength < 2 || offset + segmentLength > bytes.Length || marker is 0xda or 0xd9)
                return false;
            if (marker is 0xc0 or 0xc1 or 0xc2)
            {
                if (segmentLength < 8 || bytes[offset + 2] != 8)
                    return false;
                var height = (bytes[offset + 3] << 8) | bytes[offset + 4];
                var width = (bytes[offset + 5] << 8) | bytes[offset + 6];
                return width is >= 1 and <= 640 && height is >= 1 and <= 640 && width * height <= 230_400;
            }
            offset += segmentLength;
        }
        return false;
    }

    private static readonly JsonObject PlanSchema = JsonNode.Parse("""
        {"type":"object","additionalProperties":false,"required":["resultVersion","state","safeExplanation","shots"],
         "properties":{"resultVersion":{"type":"string"},"state":{"type":"string","enum":["ready","failed"]},
          "safeExplanation":{"type":"string"},"shots":{"type":"array","items":{"type":"object","additionalProperties":false,
           "required":["title","direction","durationSeconds"],"properties":{"title":{"type":"string"},"direction":{"type":"string"},"durationSeconds":{"type":"integer"}}}}}}
        """)!.AsObject();

    private static readonly JsonObject CutSchema = JsonNode.Parse("""
        {"type":"object","additionalProperties":false,"required":["resultVersion","state","safeExplanation","segments","narrationScript","captions"],
         "properties":{"resultVersion":{"type":"string"},"state":{"type":"string","enum":["ready","failed"]},
          "safeExplanation":{"type":"string"},"narrationScript":{"type":"string"},
          "segments":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["startMs","endMs","reason"],
           "properties":{"startMs":{"type":"integer"},"endMs":{"type":"integer"},"reason":{"type":"string"}}}},
          "captions":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["startMs","endMs","text"],
           "properties":{"startMs":{"type":"integer"},"endMs":{"type":"integer"},"text":{"type":"string"}}}}}}
        """)!.AsObject();
}
