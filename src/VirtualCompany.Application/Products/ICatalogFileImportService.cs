using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Application.Products;

public interface ICatalogFileImportService
{
    Task<CatalogFileImportPreview> PreviewAsync(Guid companyId, string fileName, Stream stream,
        CatalogFileImportOptions options, CancellationToken ct);

    Task<CatalogFileImportResult> CommitAsync(Guid companyId, string fileName, Stream stream,
        CatalogFileImportOptions options, string previewToken, CancellationToken ct);
}
