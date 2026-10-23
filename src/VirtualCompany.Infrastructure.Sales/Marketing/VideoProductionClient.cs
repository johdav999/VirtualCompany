using VirtualCompany.Shared.Contracts.Marketing;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

public sealed class MarketingVideoOptions
{
    public bool Enabled { get; set; }
    public bool AllowAiProduction { get; set; }
    public string BaseUrl { get; set; } = "http://127.0.0.1:4310/";
}

public sealed class VideoProductionClient(HttpClient http, IOptions<MarketingVideoOptions> configured) : IVideoProductionClient
{
    public async Task<IReadOnlyList<MarketingNarrationVoice>> VoicesAsync(string provider, CancellationToken ct)
    {
        if (provider is not ("openai" or "elevenlabs")) throw new ArgumentException("Choose OpenAI or ElevenLabs.");
        var response = await JsonAsync(HttpMethod.Get, $"v1/narration/voices?provider={provider}", null, null, ct);
        return response.GetProperty("voices").EnumerateArray().Select(v => new MarketingNarrationVoice(
            v.GetProperty("id").GetString()!, v.GetProperty("name").GetString()!)).ToArray();
    }
    private Uri Address(string path)
    {
        if (!Uri.TryCreate(configured.Value.BaseUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != "http" || !IPAddress.TryParse(uri.Host, out var ip) || !IPAddress.IsLoopback(ip) ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new VideoProductionException("configuration", "Configure a loopback VideoAIAgent URL for local production.");
        return new Uri(uri, path);
    }
    public async Task<VideoProductionStatus> SubmitAsync(string inputJson, string idempotencyKey, CancellationToken ct)
    {
        using var input = JsonDocument.Parse(inputJson);
        var value = input.RootElement;
        if (value.GetProperty("workflow").GetString() == "template")
        {
            var planned = await JsonAsync(HttpMethod.Post, "v1/video-plans", value.GetProperty("briefInput").GetRawText(), null, ct);
            var spec = System.Text.Json.Nodes.JsonNode.Parse(planned.GetProperty("specification").GetRawText())!.AsObject();
            if (value.TryGetProperty("templateEdits", out var edits))
                foreach (var field in new[] { "title", "message", "callToAction" })
                    if (edits.TryGetProperty(field, out var text)) spec[field] = text.GetString();
            if (value.TryGetProperty("logoDataUrl", out var logo)) spec["brand"]!["logoDataUrl"] = logo.GetString();
            return Parse(await JsonAsync(HttpMethod.Post, "v1/video-jobs", spec.ToJsonString(), idempotencyKey, ct));
        }
        return Parse(await JsonAsync(HttpMethod.Post, "v1/video-jobs", value.GetProperty("briefInput").GetRawText(), idempotencyKey, ct));
    }
    public async Task<VideoProductionStatus> GetAsync(Guid jobId, CancellationToken ct) =>
        Parse(await JsonAsync(HttpMethod.Get, $"v1/video-jobs/{jobId:D}", null, null, ct));
    public async Task CancelAsync(Guid jobId, CancellationToken ct)
    {
        using var response = await http.PostAsync(Address($"v1/video-jobs/{jobId:D}/cancel"), null, ct);
        // A completed job may win the race. The VC record still discards its output on cancellation.
        if (response.StatusCode != HttpStatusCode.Conflict) Check(response);
    }
    public async Task<byte[]> DownloadAsync(Guid jobId, CancellationToken ct)
    {
        using var response = await http.GetAsync(Address($"v1/video-jobs/{jobId:D}/video"), HttpCompletionOption.ResponseHeadersRead, ct);
        Check(response);
        if (response.Content.Headers.ContentType?.MediaType != "video/mp4" || response.Content.Headers.ContentLength > 128 * 1024 * 1024)
            throw new VideoProductionException("invalid_media", "The production service returned an unsupported video.");
        await using var source = await response.Content.ReadAsStreamAsync(ct);
        using var output = new MemoryStream();
        var buffer = new byte[65536]; int count;
        while ((count = await source.ReadAsync(buffer, ct)) > 0)
        {
            if (output.Length + count > 128 * 1024 * 1024)
                throw new VideoProductionException("media_limit", "The video exceeds the 128 MiB import limit.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }
    public async Task<VideoProductionThumbnail> DownloadThumbnailAsync(Guid jobId, CancellationToken ct)
    {
        using var response = await http.GetAsync(Address($"v1/video-jobs/{jobId:D}/thumbnail"), HttpCompletionOption.ResponseHeadersRead, ct); Check(response);
        if (response.Content.Headers.ContentType?.MediaType != "image/jpeg" || response.Content.Headers.ContentLength > 2*1024*1024)
            throw new VideoProductionException("invalid_thumbnail", "The production service returned an unsupported thumbnail.");
        await using var source = await response.Content.ReadAsStreamAsync(ct); using var output = new MemoryStream(); var buffer = new byte[65536]; int n;
        while ((n = await source.ReadAsync(buffer, ct)) > 0) { if (output.Length+n > 2*1024*1024) throw new VideoProductionException("thumbnail_limit", "Thumbnail exceeded 2 MiB."); await output.WriteAsync(buffer.AsMemory(0,n),ct); }
        return new(output.ToArray(), response.Headers.TryGetValues("X-Source-Sha256", out var values) ? values.Single() : "");
    }
    private async Task<JsonElement> JsonAsync(HttpMethod method, string path, string? body, string? key, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, Address(path));
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        using var response = await http.SendAsync(request, ct);
        Check(response);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (text.Length > 2 * 1024 * 1024) throw new VideoProductionException("invalid_response", "Production status exceeded its size limit.");
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }
    private static void Check(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var code = (int)response.StatusCode;
        throw new VideoProductionException($"http_{code}", code >= 500 || code == 429
            ? "Video production is temporarily unavailable. The request will be reconciled automatically."
            : "Video production rejected the request. Check the local service configuration and retained job diagnostics.", code >= 500 || code is 429 or 408);
    }
    private static VideoProductionStatus Parse(JsonElement job)
    {
        var result = job.TryGetProperty("result", out var r) ? r : default;
        var qa = result.ValueKind == JsonValueKind.Object ? result.GetRawText() : "{}";
        return new(job.GetProperty("id").GetGuid(), job.GetProperty("state").GetString()!,
            job.GetProperty("progress").GetProperty("percent").GetInt32(),
            job.TryGetProperty("error", out var e) ? e.GetProperty("code").GetString() : null,
            result.ValueKind == JsonValueKind.Object && result.TryGetProperty("sha256", out var hash) ? hash.GetString() : null,
            result.ValueKind == JsonValueKind.Object && result.TryGetProperty("technicalQaPassed", out var passed) && passed.ValueKind == JsonValueKind.True,
            qa, job.TryGetProperty("error", out var failure) && failure.ValueKind == JsonValueKind.Object &&
                failure.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
                    ? new string(message.GetString()!.Where(c => !char.IsControl(c) || c == '\n').Take(1000).ToArray()) : null);
    }
}

