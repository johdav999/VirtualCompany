namespace VirtualCompany.Domain.Entities;

public sealed class TestCompanyRunRecord : ICompanyOwnedEntity
{
    private TestCompanyRunRecord() { }
    public TestCompanyRunRecord(Guid companyId, Guid runId, string stepKey, string recordType, Guid recordId, string purpose)
    {
        if (companyId == Guid.Empty || runId == Guid.Empty || recordId == Guid.Empty ||
            string.IsNullOrWhiteSpace(stepKey) || stepKey.Length > 64 || string.IsNullOrWhiteSpace(recordType) || recordType.Length > 64 ||
            string.IsNullOrWhiteSpace(purpose) || purpose.Length > 64)
            throw new ArgumentException("Scoped run/step and bounded business-record provenance are required.");
        CompanyId = companyId; RunId = runId; StepKey = stepKey; RecordType = recordType; RecordId = recordId; Purpose = purpose;
    }
    public Guid CompanyId { get; private set; }
    public Guid RunId { get; private set; }
    public string StepKey { get; private set; } = null!;
    public string RecordType { get; private set; } = null!;
    public Guid RecordId { get; private set; }
    public string Purpose { get; private set; } = null!;
}
