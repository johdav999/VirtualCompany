namespace VirtualCompany.Domain.Entities;

public sealed class HmrcSandboxConnection : ICompanyOwnedEntity
{
    private HmrcSandboxConnection() { }
    public HmrcSandboxConnection(Guid companyId) { Id = Guid.NewGuid(); CompanyId = companyId; }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public string VatRegistrationNumber { get; private set; } = "";
    public string? StateHash { get; private set; }
    public string? ProtectedVerifier { get; private set; }
    public Guid AuthorizedBy { get; private set; }
    public DateTime? StateExpiresUtc { get; private set; }
    public string? ProtectedAccessToken { get; private set; }
    public DateTime? TokenExpiresUtc { get; private set; }
    public long Version { get; private set; } = 1;
    public void Begin(string vrn, string hash, string verifier, Guid actor, DateTime expires)
    {
        Disconnect(); VatRegistrationNumber = vrn; StateHash = hash; ProtectedVerifier = verifier;
        AuthorizedBy = actor; StateExpiresUtc = expires; Version++;
    }
    public void ConsumeState() { StateHash = null; ProtectedVerifier = null; StateExpiresUtc = null; Version++; }
    public void Connect(string token, DateTime expires) { ProtectedAccessToken = token; TokenExpiresUtc = expires; Version++; }
    public void Disconnect() { ConsumeState(); ProtectedAccessToken = null; TokenExpiresUtc = null; Version++; }
}
