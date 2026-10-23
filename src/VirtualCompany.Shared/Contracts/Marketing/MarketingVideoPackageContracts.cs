namespace VirtualCompany.Shared.Contracts.Marketing;
public sealed record CreateMarketingVideoPackageRequest(int ExpectedBriefVersion, int DurationSeconds = 12);
public sealed record MarketingVideoPackageFormat(string Format, MarketingVideoDto Video);
public sealed record MarketingVideoPackageDto(Guid Id, Guid BriefId, int BriefVersion, string Title, string PostText,
    DateTime CreatedUtc, IReadOnlyList<MarketingVideoPackageFormat> Formats, IReadOnlyList<MarketingVideoPackageExportDto> Exports);
public sealed record MarketingVideoPackageExportDto(Guid Id, string Sha256, long Bytes, DateTime CreatedUtc, string ManifestJson);
public sealed record MarketingVideoExportSelection(Guid VideoId, string ExpectedChecksum);
public sealed record ExportMarketingVideoPackageRequest(IReadOnlyList<MarketingVideoExportSelection> Videos);
