namespace VirtualCompany.Domain.Entities;
public sealed class MarketingVideoPackage : ICompanyOwnedEntity
{
    public DateTime? ArchivedUtc { get; private set; }
    public void Archive() => ArchivedUtc ??= DateTime.UtcNow;
    private MarketingVideoPackage() { }
    public MarketingVideoPackage(Guid id, Guid companyId, Guid briefId, int briefVersion, Guid userId, string title,
        string briefJson, string postText, string inputHash, Guid portrait, Guid square, Guid landscape)
    {
      if (id == Guid.Empty || companyId == Guid.Empty || briefId == Guid.Empty || userId == Guid.Empty || briefVersion < 1 ||
          new[] {portrait, square, landscape}.Any(x => x == Guid.Empty) || new[] {portrait, square, landscape}.Distinct().Count() != 3)
          throw new ArgumentException("Company, actor, versioned brief and three distinct format families are required.");
      Id=id; CompanyId=companyId; BriefId=briefId; BriefVersion=briefVersion; RequestedByUserId=userId; Title=title;
      BriefJson=briefJson; PostText=postText; InputHash=inputHash; PortraitFamilyId=portrait; SquareFamilyId=square; LandscapeFamilyId=landscape; CreatedUtc=DateTime.UtcNow; }
    public Guid Id {get;private set;} public Guid CompanyId {get;private set;} public Guid BriefId {get;private set;}
    public int BriefVersion {get;private set;} public Guid RequestedByUserId {get;private set;} public string Title {get;private set;} = "";
    public string BriefJson {get;private set;} = ""; public string PostText {get;private set;} = ""; public string InputHash {get;private set;} = "";
    public Guid PortraitFamilyId {get;private set;} public Guid SquareFamilyId {get;private set;} public Guid LandscapeFamilyId {get;private set;} public DateTime CreatedUtc {get;private set;}
}
public sealed class MarketingVideoPackageExport : ICompanyOwnedEntity
{
    private MarketingVideoPackageExport() { }
    public MarketingVideoPackageExport(Guid id, Guid companyId, Guid packageId, Guid userId, string manifest, string checksum, string storageKey, long bytes)
    { Id=id;CompanyId=companyId;PackageId=packageId;RequestedByUserId=userId;ManifestJson=manifest;Sha256=checksum;StorageKey=storageKey;Bytes=bytes;CreatedUtc=DateTime.UtcNow; }
    public Guid Id {get;private set;} public Guid CompanyId {get;private set;} public Guid PackageId {get;private set;} public Guid RequestedByUserId {get;private set;}
    public string ManifestJson {get;private set;} = ""; public string Sha256 {get;private set;} = ""; public string StorageKey {get;private set;} = "";
    public long Bytes {get;private set;} public DateTime CreatedUtc {get;private set;}
}
