using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Infrastructure.Products;

internal sealed record CatalogFileRow(
    int RowNumber, string? ProductCode, string? OfferingCode, string? Name, string? ProductType,
    string? Description, string? Unit, string? PriceType, decimal? Amount, string? Currency,
    string? TaxBasis, string? ArtworkUrl, IReadOnlyList<CatalogFileImportIssue> Issues, string? ProductName = null);

internal sealed record CatalogFileReadResult(
    IReadOnlyList<string> Sheets, string? Sheet, IReadOnlyList<CatalogFileImportColumn> Columns,
    IReadOnlyDictionary<string, int> Mapping, IReadOnlyList<CatalogFileRow> Rows,
    IReadOnlyList<CatalogFileImportIssue> Issues);
