using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using VirtualCompany.Application.Marketing;
namespace VirtualCompany.Infrastructure.Sales;
public static class MarketingFacebookVideoReconciliation
{
    public static async Task<MarketingChannelDispatchResult> ReadAsync(HttpClient client, string version, string reference, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://graph.facebook.com/{version}/{Uri.EscapeDataString(reference)}?fields=id,status,published,permalink_url");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await client.SendAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new("ambiguous", reference, "reauthorization_required", "Renew authorization before verifying this video.", true);
            if (!response.IsSuccessStatusCode) return new("ambiguous", reference, "video_verification_pending", "Provider could not yet verify the video. Do not resend it.");
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = body.RootElement;
            var ready = root.TryGetProperty("status", out var status) && status.TryGetProperty("video_status", out var state) && state.GetString() == "ready";
            var published = root.TryGetProperty("published", out var pub) && pub.ValueKind == JsonValueKind.True;
            return ready && published ? new("succeeded", reference, "video_published", "Provider confirms the video is ready and published.")
                : new("ambiguous", reference, "video_processing", "Video is processing or publication is not yet confirmed. Do not resend it.");
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        { return new("ambiguous", reference, "video_verification_pending", "Provider verification is unavailable. Do not resend it."); }
    }
}
