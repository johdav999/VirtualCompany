namespace VirtualCompany.Domain.Entities;

public sealed class ReportArtifact : ICompanyOwnedEntity
{
    private ReportArtifact() { }
    public ReportArtifact(Guid id, Guid companyId, Guid runId, string format, string fileName,
        string contentType, string checksum, byte[] content, DateTime createdUtc)
    {
        Id = id; CompanyId = companyId; RunId = runId; Format = format; FileName = fileName;
        ContentType = contentType; Checksum = checksum; Content = content; CreatedUtc = createdUtc;
    }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid RunId { get; private set; }
    public string Format { get; private set; } = null!;
    public string FileName { get; private set; } = null!;
    public string ContentType { get; private set; } = null!;
    public string Checksum { get; private set; } = null!;
    public byte[] Content { get; private set; } = null!;
    public DateTime CreatedUtc { get; private set; }
}
