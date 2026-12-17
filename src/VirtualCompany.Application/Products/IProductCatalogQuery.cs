using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Application.Products;

public interface IProductCatalogQuery
{
    Task<IReadOnlyList<OfferingRevisionDto>> ListAsync(Guid companyId, CancellationToken ct, string? market = null, string? channel = null);
    Task<OfferingRevisionDto?> GetAsync(Guid companyId, Guid revisionId, CancellationToken ct, string? market = null, string? channel = null);
    Task<CatalogDto> WorkspaceAsync(Guid companyId, CancellationToken ct);
    Task<IReadOnlyList<CatalogImportDto>> ImportsAsync(Guid companyId, CancellationToken ct);
}

public interface IProductCatalogCommands
{
    Task<OfferingRevisionDto> DraftAsync(Guid companyId, SaveCatalogDraftRequest request, CancellationToken ct);
    Task<CatalogReviewDto> SubmitAsync(Guid companyId, Guid revisionId, CancellationToken ct);
    Task RetireAsync(Guid companyId, Guid revisionId, CancellationToken ct);
}
