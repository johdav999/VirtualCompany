namespace VirtualCompany.Domain.Entities;

public sealed class MarketingVideoProduction : ICompanyOwnedEntity
{
    private MarketingVideoProduction() { }
    public MarketingVideoProduction(Guid id, Guid companyId, Guid userId, Guid briefId, int briefVersion,
        Guid? campaignId, string title, string language, string inputJson, string inputHash,
        int durationSeconds, string format, string workflow, bool narration, Guid? familyId = null, int versionNumber = 1, Guid? parentProductionId = null, string feedback = "")
    {
        if (id == Guid.Empty || companyId == Guid.Empty || userId == Guid.Empty || briefId == Guid.Empty || briefVersion < 1)
            throw new ArgumentException("Company, actor and versioned brief are required.");
        Id = id; CompanyId = companyId; RequestedByUserId = userId; BriefId = briefId; BriefVersion = briefVersion;
        CampaignId = campaignId; Title = title; Language = language; InputJson = inputJson; InputHash = inputHash;
        DurationSeconds = durationSeconds; Format = format; Workflow = workflow; Narration = narration;
        FamilyId = familyId ?? id; VersionNumber = versionNumber; ParentProductionId = parentProductionId; Feedback = feedback;
        CreatedUtc = UpdatedUtc = DateTime.UtcNow; NextPollUtc = CreatedUtc;
    }
    public Guid FamilyId { get; private set; }
    public int VersionNumber { get; private set; } = 1;
    public Guid? ParentProductionId { get; private set; }
    public string Feedback { get; private set; } = "";
    public string OutputSha256 { get; private set; } = "";
    public string ApprovalState { get; private set; } = "unreviewed";
    public int ReviewVersion { get; private set; } = 1;
    public Guid? ApprovalRequestId { get; private set; }
    public Guid? ApprovedByUserId { get; private set; }
    public DateTime? ApprovedUtc { get; private set; }
    public string? ApprovedEvidenceHash { get; private set; }
    public void BindApproval(Guid approvalId) { ApprovalRequestId = approvalId; ApprovalState = "pending"; ReviewVersion++; }
    public void ReviewDecision(string state, Guid? reviewer, string? evidenceHash)
    {
        ApprovalState = state; ReviewVersion++; UpdatedUtc = DateTime.UtcNow;
        if (state == "approved") { ApprovedByUserId = reviewer; ApprovedUtc = DateTime.UtcNow; ApprovedEvidenceHash = evidenceHash; }
    }
    public void SupersedeReview() { ApprovalState = "superseded"; ReviewVersion++; UpdatedUtc = DateTime.UtcNow; }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public Guid BriefId { get; private set; }
    public int BriefVersion { get; private set; }
    public Guid? CampaignId { get; private set; }
    public string Title { get; private set; } = "";
    public string Language { get; private set; } = "";
    public string InputJson { get; private set; } = "";
    public string InputHash { get; private set; } = "";
    public int DurationSeconds { get; private set; }
    public string Format { get; private set; } = "";
    public string Workflow { get; private set; } = "";
    public bool Narration { get; private set; }
    public string State { get; private set; } = "queued";
    public int Progress { get; private set; }
    public Guid? ExternalJobId { get; private set; }
    public Guid? AssetId { get; private set; }
    public bool CancelRequested { get; private set; }
    public int FailureCount { get; private set; }
    public string? FailureCode { get; private set; }
    public string? FailureSummary { get; private set; }
    public string QaJson { get; private set; } = "{}";
    public Guid? LeaseToken { get; private set; }
    public DateTime? LeaseExpiresUtc { get; private set; }
    public DateTime NextPollUtc { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public void Record(Guid jobId, string state, int progress, string qaJson)
    { ExternalJobId = jobId; State = state; Progress = Math.Clamp(progress, 0, 99); QaJson = qaJson; FailureCount = 0; FailureCode = FailureSummary = null; }
    public void Submitting() { State = "submitting"; UpdatedUtc = DateTime.UtcNow; }
    public void Ready(Guid assetId, string checksum = "") { AssetId = assetId; OutputSha256 = checksum; State = "ready"; Progress = 100; }
    public void Cancel() { State = "cancelled"; FailureCode = FailureSummary = null; }
    public void Fail(string code, string summary) { State = "failed"; FailureCode = code; FailureSummary = summary; }
    public void Defer(string code, string summary)
    { FailureCount++; FailureCode = code; FailureSummary = summary; }
    public void Release()
    {
        UpdatedUtc = DateTime.UtcNow;
        NextPollUtc = UpdatedUtc.AddSeconds(FailureCount > 0 ? Math.Min(300, 5 * Math.Pow(2, Math.Min(FailureCount, 6))) : 3);
        LeaseToken = null; LeaseExpiresUtc = null;
    }
}
