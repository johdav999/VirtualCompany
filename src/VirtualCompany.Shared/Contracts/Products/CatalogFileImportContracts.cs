namespace VirtualCompany.Shared.Contracts.Products;

public static class CatalogFileImportLimits
{
    public const int FileBytes = 5 * 1024 * 1024;
    public const int RequestBytes = FileBytes + 64 * 1024;
    public const int Rows = 500;
    public const int Columns = 128;
}

public sealed record CatalogFileImportOptions(
    string Preset = "generic", string? Sheet = null, string? NumberCulture = null,
    string? Currency = null, string? TaxBasis = null, IReadOnlyDictionary<string, int>? Mapping = null);

public sealed record CatalogFileImportColumn(int Index, string Name);
public sealed record CatalogFileImportIssue(string Code, string? Field = null);

public sealed record CatalogFileImportRow(
    int RowNumber, string? ProductCode, string? OfferingCode, string? Name, string? ProductType,
    string? PriceType, decimal? Amount, string? Currency, string? TaxBasis, string Action,
    IReadOnlyList<CatalogFileImportIssue> Issues, Guid? RevisionId = null, string? Description = null,
    string? Unit = null, string? ProductName = null);

public sealed record CatalogFileImportPreview(
    IReadOnlyList<string> Sheets, string? Sheet, IReadOnlyList<CatalogFileImportColumn> Columns,
    IReadOnlyDictionary<string, int> Mapping, IReadOnlyList<CatalogFileImportRow> Rows,
    IReadOnlyList<CatalogFileImportIssue> Issues, string? PreviewToken);

public sealed record CatalogFileImportResult(int Created, int Unchanged, IReadOnlyList<Guid> RevisionIds);
