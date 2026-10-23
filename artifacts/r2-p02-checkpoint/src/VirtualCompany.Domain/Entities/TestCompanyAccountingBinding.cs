namespace VirtualCompany.Domain.Entities;

public sealed class TestCompanyAccountingBinding : ICompanyOwnedEntity
{
    public Guid CompanyId { get; private set; }
    public string Provider { get; private set; } = "fortnox";
    public Guid ConnectionId { get; private set; }
    public string OrganisationId { get; private set; } = "";
    public string OrganisationNumber { get; private set; } = "";
    public string Environment { get; private set; } = "dedicated_test_organisation";
    public string Endpoint { get; private set; } = "";
    public string CredentialFingerprint { get; private set; } = "";
    public string BindingFingerprint { get; private set; } = "";
    public string EvidenceReference { get; private set; } = "";
    public string AllowedOperation { get; private set; } = "export_committed_voucher";
    public long Generation { get; private set; }
    public long Revision { get; private set; }
    public Guid ReviewedByUserId { get; private set; }
    public DateTime VerifiedUtc { get; private set; }
    public bool Revoked { get; private set; }
    private TestCompanyAccountingBinding() { }
    public TestCompanyAccountingBinding(Guid companyId) => CompanyId = companyId;
    public void Bind(Guid connectionId, string organisationId, string organisationNumber, string endpoint,
        string credentials, string fingerprint, string evidence, long generation, Guid actor, DateTime now)
    {
        ConnectionId = connectionId; OrganisationId = organisationId; OrganisationNumber = organisationNumber;
        Endpoint = endpoint; CredentialFingerprint = credentials; BindingFingerprint = fingerprint;
        EvidenceReference = evidence; Generation = generation; ReviewedByUserId = actor; VerifiedUtc = now;
        Revoked = false; Revision++;
    }
    public void Revoke() { Revoked = true; Revision++; }
}

public sealed class TestCompanyAccountingExportIntent : ICompanyOwnedEntity
{
    public Guid CompanyId { get; private set; }
    public Guid ExportId { get; private set; }
    public Guid WriteRequestId { get; private set; }
    public Guid ConnectionId { get; private set; }
    public Guid ActorUserId { get; private set; }
    public long Generation { get; private set; }
    public long BindingRevision { get; private set; }
    public long AuthorityVersion { get; private set; }
    public string BindingFingerprint { get; private set; } = "";
    public DateTime CreatedUtc { get; private set; }
    private TestCompanyAccountingExportIntent() { }
    public TestCompanyAccountingExportIntent(TestCompanyAccountingBinding binding, Guid exportId, Guid writeRequestId, Guid actor, DateTime now, long authorityVersion)
    {
        CompanyId = binding.CompanyId; ExportId = exportId; WriteRequestId = writeRequestId;
        ConnectionId = binding.ConnectionId; ActorUserId = actor; Generation = binding.Generation;
        AuthorityVersion = authorityVersion; BindingRevision = binding.Revision; BindingFingerprint = binding.BindingFingerprint; CreatedUtc = now;
    }
}
