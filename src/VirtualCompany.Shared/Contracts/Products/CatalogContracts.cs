namespace VirtualCompany.Shared.Contracts.Products;

public sealed record CatalogDto(bool CanManage, IReadOnlyList<OfferingRevisionDto> Revisions,
    IReadOnlyList<CatalogCampaignDto>? LiveCampaigns = null);

public sealed record CatalogCampaignDto(Guid CampaignId, Guid RevisionId, string Name);

public sealed record OfferingRevisionDto(
    Guid ProductId, Guid ProductRevisionId, Guid OfferingId, Guid RevisionId, int Revision,
    string ProductCode, string ProductName, string ProductType, string Description, string Capabilities,
    string Limitations, string? ArtworkUrl, Guid OwnerId, string OfferingCode, string Name, string Summary,
    string Conditions, string Unit, string PriceType, decimal? Amount, string? Currency, string? TaxBasis,
    string? Market, string? Channel, DateTime? ValidFromUtc, DateTime? ValidToUtc,
    string Status, Guid? ApprovalId, bool IsAvailable, Guid? SourceDocumentId);

public sealed record SaveCatalogDraftRequest(
    string ProductCode, string ProductName, string ProductType, string Description, string Capabilities,
    string Limitations, string? ArtworkUrl, string OfferingCode, string Name, string Summary,
    string Conditions, string Unit, string PriceType, decimal? Amount, string? Currency, string? TaxBasis,
    string? Market, string? Channel, DateTime? ValidFromUtc, DateTime? ValidToUtc,
    Guid? PreviousRevisionId = null, Guid? SourceDocumentId = null);

public sealed record CatalogImportDto(Guid DocumentId, string Title, string Preview, string ProductCode, bool IsMatch);
public sealed record CatalogReviewDto(Guid ApprovalId);
