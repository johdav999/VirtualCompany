namespace VirtualCompany.Domain.Entities;

public sealed class TestCompanyExecutionAttempt : ICompanyOwnedEntity
{
    private TestCompanyExecutionAttempt() { }
    public TestCompanyExecutionAttempt(Guid companyId, long generation, string businessKey, string kind, Guid ownerToken, DateTime now)
    {
        if (companyId == Guid.Empty || generation < 0 || string.IsNullOrWhiteSpace(businessKey) || businessKey.Length > 256)
            throw new ArgumentException("A company, generation and bounded business key are required.");
        Id = Guid.NewGuid(); CompanyId = companyId; Generation = generation; BusinessKey = businessKey;
        Kind = kind; OwnerToken = ownerToken; StartedUtc = now; ExpiresUtc = now.AddMinutes(10); State = "started";
    }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public long Generation { get; private set; }
    public string BusinessKey { get; private set; } = null!;
    public string Kind { get; private set; } = null!;
    public Guid OwnerToken { get; private set; }
    public string State { get; private set; } = null!;
    public DateTime StartedUtc { get; private set; }
    public DateTime ExpiresUtc { get; private set; }
    public DateTime? CompletedUtc { get; private set; }
    public string? ReasonCode { get; private set; }
    public void Finish(Guid ownerToken, bool ambiguous, string? reasonCode, DateTime now)
    {
        if (ownerToken != OwnerToken || State != "started") throw new InvalidOperationException("Only the reserving worker may finish its active attempt.");
        State = ambiguous ? "reconciliation_required" : "completed";
        ReasonCode = reasonCode; CompletedUtc = now;
    }
    public void ConfirmSubmission(DateTime now)
    {
        if (Kind != "send") throw new InvalidOperationException("Provider confirmation only resolves send attempts.");
        State = "completed"; CompletedUtc = now; ReasonCode = "test_company_submission_confirmed";
    }
}
