namespace VirtualCompany.Domain.Entities;

public sealed class TestCompanyResetPreview : ICompanyOwnedEntity
{
    private TestCompanyResetPreview() { }
    public TestCompanyResetPreview(Guid companyId, Guid actor, string fingerprint, string snapshot, DateTime now)
    { Id = Guid.NewGuid(); CompanyId = companyId; ActorUserId = actor; Fingerprint = fingerprint; SnapshotJson = snapshot; CreatedUtc = now; ExpiresUtc = now.AddMinutes(15); }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid ActorUserId { get; private set; }
    public string Fingerprint { get; private set; } = null!;
    public string SnapshotJson { get; private set; } = null!;
    public DateTime CreatedUtc { get; private set; }
    public DateTime ExpiresUtc { get; private set; }
}

public sealed class TestCompanyResetOperation : ICompanyOwnedEntity
{
    private TestCompanyResetOperation() { }
    public TestCompanyResetOperation(Guid companyId, Guid actor, Guid preview, long generation, Guid baseline,
        string template, string fingerprint, string snapshot, DateTime now)
    {
        Id = Guid.NewGuid(); CompanyId = companyId; ActorUserId = actor; PreviewId = preview;
        SourceGeneration = generation; TargetGeneration = checked(generation + 1); BaselineRunId = baseline;
        TemplateVersion = template; Fingerprint = fingerprint; SnapshotJson = snapshot; CreatedUtc = now; State = "running";
    }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid ActorUserId { get; private set; }
    public Guid PreviewId { get; private set; }
    public long SourceGeneration { get; private set; }
    public long TargetGeneration { get; private set; }
    public Guid BaselineRunId { get; private set; }
    public string TemplateVersion { get; private set; } = null!;
    public string Fingerprint { get; private set; } = null!;
    public string SnapshotJson { get; private set; } = null!;
    public string State { get; private set; } = null!;
    public int CompletedStages { get; private set; }
    public string? FailureCode { get; private set; }
    public string? FailureMessage { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? CompletedUtc { get; private set; }
    public void Checkpoint(int stage)
    { if (stage != CompletedStages + 1) throw new InvalidOperationException("Reset stages must commit in order."); CompletedStages = stage; State = "running"; FailureCode = FailureMessage = null; }
    public void Interrupted(string code, string message) { State = "recovery_required"; FailureCode = code; FailureMessage = message; }
    public void Complete(DateTime now) { if (CompletedStages != 6) throw new InvalidOperationException("Reset is incomplete."); State = "completed"; CompletedUtc = now; FailureCode = FailureMessage = null; }
}
