using VirtualCompany.Shared.Contracts.Marketing;
namespace VirtualCompany.Web.Services;
public sealed partial class MarketingApiClient
{
    public Task<bool> ArchiveVideoPackageAsync(Guid companyId, Guid id, CancellationToken ct = default) =>
        SendAsync<object, bool>(companyId, HttpMethod.Post, $"api/marketing/video-packages/{id:D}/archive", new { }, ct);
    public Task<IReadOnlyList<MarketingVideoPackageDto>> GetVideoPackagesAsync(Guid companyId, Guid briefId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<MarketingVideoPackageDto>>(companyId, $"api/marketing/content/{briefId:D}/video-packages", ct);
    public Task<MarketingVideoPackageDto> CreateVideoPackageAsync(Guid companyId, Guid briefId, CreateMarketingVideoPackageRequest request, CancellationToken ct = default) =>
        SendAsync<CreateMarketingVideoPackageRequest, MarketingVideoPackageDto>(companyId, HttpMethod.Post, $"api/marketing/content/{briefId:D}/video-packages", request, ct);
    public Task<MarketingVideoPackageExportDto> ExportVideoPackageAsync(Guid companyId, Guid id, ExportMarketingVideoPackageRequest request, CancellationToken ct = default) =>
        SendAsync<ExportMarketingVideoPackageRequest, MarketingVideoPackageExportDto>(companyId, HttpMethod.Post, $"api/marketing/video-packages/{id:D}/exports", request, ct);
    public static string VideoPackageUrl(Guid companyId, Guid id) => $"/marketing/video-package/{companyId:D}/{id:D}";
}
