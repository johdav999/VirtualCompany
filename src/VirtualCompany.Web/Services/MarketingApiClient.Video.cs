using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Web.Services;

public sealed partial class MarketingApiClient
{
    public Task<IReadOnlyList<MarketingNarrationVoice>> GetVideoVoicesAsync(Guid companyId, string provider, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<MarketingNarrationVoice>>(companyId, $"api/marketing/video-production/voices?provider={Uri.EscapeDataString(provider)}", ct);
    public async Task DeleteVideoAsync(Guid companyId, Guid id, CancellationToken ct = default) =>
        await SendNoContentAsync(companyId, HttpMethod.Delete, $"api/marketing/videos/{id:D}", new { }, ct);
    public Task<MarketingVideoConfiguration> GetVideoConfigurationAsync(Guid companyId, CancellationToken ct = default) =>
        GetAsync<MarketingVideoConfiguration>(companyId, "api/marketing/video-production/config", ct);
    public Task<IReadOnlyList<MarketingVideoDto>> GetVideosAsync(Guid companyId, Guid briefId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<MarketingVideoDto>>(companyId, $"api/marketing/content/{briefId:D}/videos", ct);
    public Task<MarketingVideoDto> CreateVideoAsync(Guid companyId, Guid briefId, CreateMarketingVideoRequest request, CancellationToken ct = default) =>
        SendAsync<CreateMarketingVideoRequest, MarketingVideoDto>(companyId, HttpMethod.Post, $"api/marketing/content/{briefId:D}/videos", request, ct);
    public Task<MarketingVideoDto> CancelVideoAsync(Guid companyId, Guid id, CancellationToken ct = default) =>
        SendAsync<object, MarketingVideoDto>(companyId, HttpMethod.Post, $"api/marketing/videos/{id:D}/cancel", new { }, ct);
    public Task<MarketingVideoDto> ReviseVideoAsync(Guid companyId, Guid id, ReviseMarketingVideoRequest request, CancellationToken ct = default) =>
        SendAsync<ReviseMarketingVideoRequest, MarketingVideoDto>(companyId, HttpMethod.Post, $"api/marketing/videos/{id:D}/revisions", request, ct);
    public Task<MarketingVideoApprovalReview> ReviewVideoAsync(Guid companyId, Guid id, ReviewMarketingVideoRequest request, CancellationToken ct = default) =>
        SendAsync<ReviewMarketingVideoRequest, MarketingVideoApprovalReview>(companyId, HttpMethod.Post, $"api/marketing/videos/{id:D}/approval-review", request, ct);
    public Task<MarketingVideoDto> ApproveVideoAsync(Guid companyId, Guid id, ApproveMarketingVideoRequest request, CancellationToken ct = default) =>
        SendAsync<ApproveMarketingVideoRequest, MarketingVideoDto>(companyId, HttpMethod.Post, $"api/marketing/videos/{id:D}/approve", request, ct);
    public Task<MarketingChannelActionViewModel> PublishVideoAsync(Guid companyId, Guid id, PublishMarketingVideoRequest request, CancellationToken ct = default) =>
        SendAsync<PublishMarketingVideoRequest, MarketingChannelActionViewModel>(companyId, HttpMethod.Post, $"api/marketing/videos/{id:D}/publications", request, ct);
    public Task<MarketingChannelActionViewModel> ResumeVideoPublicationAsync(Guid companyId, Guid id, CancellationToken ct = default) =>
        SendAsync<object, MarketingChannelActionViewModel>(companyId, HttpMethod.Post, $"api/marketing/video-publications/{id:D}/resume", new { }, ct);
    public static string VideoUrl(Guid companyId, Guid id) => $"/marketing/video-preview/{companyId:D}/{id:D}";
}

public static class MarketingVideoPreviewEndpoint
{
    public static void MapMarketingVideoPreview(this WebApplication app)
    {
        app.MapGet("/marketing/video-package/{company:guid}/{id:guid}",
            async (Guid company, Guid id, ICompanyApiTransport transport, HttpContext context, CancellationToken ct) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                using var response = await transport.SendAsync(company, HttpMethod.Get, $"api/marketing/video-package-exports/{id:D}/content", null, ct);
                if (!response.IsSuccessStatusCode) return Results.StatusCode((int)response.StatusCode);
                if (response.Content.Headers.ContentLength > 128 * 1024 * 1024) return Results.StatusCode(413);
                return Results.File(await response.Content.ReadAsByteArrayAsync(ct), "application/zip", "campaign-package.zip");
            });
        app.MapGet("/marketing/video-preview/{company:guid}/{id:guid}",
            async (Guid company, Guid id, ICompanyApiTransport transport, HttpContext context, CancellationToken ct) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.Headers["Referrer-Policy"] = "no-referrer";
                using var response = await transport.SendAsync(company, HttpMethod.Get, $"api/marketing/videos/{id:D}/content", null, ct);
                if (!response.IsSuccessStatusCode) return Results.StatusCode((int)response.StatusCode);
                return Results.File(await response.Content.ReadAsByteArrayAsync(ct), "video/mp4", enableRangeProcessing: true);
            });
    }
}

