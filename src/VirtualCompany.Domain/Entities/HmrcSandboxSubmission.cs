namespace VirtualCompany.Domain.Entities;

public static class HmrcSandboxSubmissionStatuses
{
    public const string Queued = "queued";
    public const string Sending = "sending";
    public const string Accepted = "accepted";
    public const string Blocked = "blocked";
    public const string ReconciliationRequired = "reconciliation_required";
    public const string Reconciled = "reconciled";
}

public sealed class HmrcSandboxSubmission : ICompanyOwnedEntity
{
    private HmrcSandboxSubmission() { }
    public HmrcSandboxSubmission(Guid companyId, Guid returnId, string vrn, string periodKey,
        string reviewHash, string payload, string protectedHeaders, Guid actor, DateTime now)
    {
        Id = Guid.NewGuid(); CompanyId = companyId; VatReturnId = returnId; VatRegistrationNumber = vrn;
        PeriodKey = periodKey; ReviewHash = reviewHash; PayloadJson = payload; ProtectedHeaders = protectedHeaders;
        ApprovedBy = actor; CreatedUtc = UpdatedUtc = now;
    }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid VatReturnId { get; private set; }
    public string VatRegistrationNumber { get; private set; } = "";
    public string PeriodKey { get; private set; } = "";
    public string ReviewHash { get; private set; } = "";
    public string PayloadJson { get; private set; } = "";
    public string ProtectedHeaders { get; private set; } = "";
    public Guid ApprovedBy { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public string Status { get; private set; } = HmrcSandboxSubmissionStatuses.Queued;
    public string? ReceiptId { get; private set; }
    public string? FormBundleNumber { get; private set; }
    public string? FailureCode { get; private set; }
    public long Version { get; private set; } = 1;
    public void Transition(string status, DateTime now, string? failure = null)
    { Status = status; UpdatedUtc = now; FailureCode = failure; Version++; }
    public void Accept(string? receipt, string bundle, DateTime now)
    { ReceiptId = receipt; FormBundleNumber = bundle; Transition(HmrcSandboxSubmissionStatuses.Accepted, now); }
}
