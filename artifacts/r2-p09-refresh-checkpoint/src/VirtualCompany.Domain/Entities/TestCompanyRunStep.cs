namespace VirtualCompany.Domain.Entities;

public sealed class TestCompanyRunStep : ICompanyOwnedEntity
{
    private TestCompanyRunStep() { }
    public TestCompanyRunStep(Guid companyId, Guid runId, string key, int order)
    {
        if (companyId == Guid.Empty || runId == Guid.Empty || string.IsNullOrWhiteSpace(key) || key.Length > 64 || order < 0)
            throw new ArgumentException("Company, run, bounded step key and non-negative order are required.");
        CompanyId = companyId; RunId = runId; Key = key; Order = order; Status = "queued"; WaitingCondition = order > 0 ? "previous_step" : "worker_dispatch";
    }
    public Guid CompanyId { get; private set; }
    public Guid RunId { get; private set; }
    public string Key { get; private set; } = null!;
    public int Order { get; private set; }
    public string Status { get; private set; } = null!;
    public int Attempts { get; private set; }
    public int RecoveryCount { get; private set; }
    public void AuthorizeRecovery()
    {
        if (Status == "completed" || RecoveryCount >= 3) throw new InvalidOperationException("This step cannot receive another recovery batch.");
        RecoveryCount++; Status = "queued"; FailureCode = FailureMessage = null; WaitingCondition = "worker_dispatch";
    }
    public DateTime? StartedUtc { get; private set; }
    public DateTime? CompletedUtc { get; private set; }
    public string? FailureCode { get; private set; }
    public string? FailureMessage { get; private set; }
    public string? WaitingCondition { get; private set; }
    public string? ExternalMessageId { get; private set; }
    public string? ProviderReference { get; private set; }
    public void ReserveSubmission(string messageId)
    {
        if (ExternalMessageId is not null) throw new InvalidOperationException("An existing submission must be reconciled, never resent.");
        Start(); ExternalMessageId = messageId; Status = "ambiguous"; WaitingCondition = "submission_reconciliation";
    }
    public void Submitted(string? providerReference)
    { ProviderReference = providerReference; Wait("receipt"); }
    public void Uncertain(string message)
    { Status = "ambiguous"; WaitingCondition = "submission_reconciliation"; FailureCode = "supplier_submission_unknown"; FailureMessage = message; }
    public void Wait(string condition, string? message = null)
    { Status = "waiting"; WaitingCondition = condition; FailureMessage = message; FailureCode = null; }
    public ICollection<TestCompanyRunRecord> Records { get; } = new List<TestCompanyRunRecord>();
    public void Start()
    {
        if (Status is "completed" or "failed") throw new InvalidOperationException("A terminal step cannot be claimed again.");
        Attempts++; StartedUtc = DateTime.UtcNow; Status = "running"; WaitingCondition = null;
    }
    public void Complete() { Status = "completed"; CompletedUtc = DateTime.UtcNow; FailureCode = FailureMessage = WaitingCondition = null; }
    public void Fail(string code, string message, bool permanent)
    { FailureCode = code; FailureMessage = message; Status = permanent ? "failed" : "retry_scheduled"; WaitingCondition = permanent ? "operator_review" : "outbox_retry"; }
}
