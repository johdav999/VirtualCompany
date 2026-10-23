using VirtualCompany.Shared.Contracts.Marketing;
namespace VirtualCompany.Application.Marketing;
public interface IMarketingVideoPackageService
{
    Task ArchiveAsync(Guid companyId, Guid userId, Guid packageId, CancellationToken ct);
    Task<IReadOnlyList<MarketingVideoPackageDto>> ListAsync(Guid companyId, Guid briefId, CancellationToken ct);
    Task<MarketingVideoPackageDto> CreateAsync(Guid companyId, Guid userId, Guid briefId, CreateMarketingVideoPackageRequest request, CancellationToken ct);
    Task<MarketingVideoPackageExportDto> ExportAsync(Guid companyId, Guid userId, Guid packageId, ExportMarketingVideoPackageRequest request, CancellationToken ct);
    Task<Stream> OpenExportAsync(Guid companyId, Guid exportId, CancellationToken ct);
}
public sealed record VideoProductionThumbnail(byte[] Content, string SourceSha256);
