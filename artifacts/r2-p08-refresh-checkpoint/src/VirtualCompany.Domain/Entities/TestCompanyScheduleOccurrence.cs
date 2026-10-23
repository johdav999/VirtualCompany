namespace VirtualCompany.Domain.Entities;

public sealed class TestCompanyScheduleOccurrence : ICompanyOwnedEntity
{
    private TestCompanyScheduleOccurrence() { }
    public TestCompanyScheduleOccurrence(Guid companyId, Guid scheduleId, long generation, DateTime dueUtc,
        DateOnly localDate, int recordCount, string? skipReason, DateTime now)
    {
        Id = Guid.NewGuid(); CompanyId = companyId; ScheduleId = scheduleId; Generation = generation;
        DueUtc = dueUtc; LocalDate = localDate; BudgetDateUtc = DateOnly.FromDateTime(now); RecordCount = recordCount;
        State = skipReason is null ? "reserved" : "skipped"; ReasonCode = skipReason; UpdatedUtc = now;
    }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid ScheduleId { get; private set; }
    public long Generation { get; private set; }
    public DateTime DueUtc { get; private set; }
    public DateOnly LocalDate { get; private set; }
    public DateOnly BudgetDateUtc { get; private set; }
    public int RecordCount { get; private set; }
    public string State { get; private set; } = null!;
    public string? ReasonCode { get; private set; }
    public Guid? ClaimToken { get; private set; }
    public DateTime? ClaimExpiresUtc { get; private set; }
    public int Attempts { get; private set; }
    public Guid? RunId { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public void Claim(Guid token, DateTime now)
    { ClaimToken = token; ClaimExpiresUtc = now.AddMinutes(11); State = "running"; Attempts++; ReasonCode = null; UpdatedUtc = now; }
    public void Finish(string state, string? reason, DateTime now, Guid? runId = null)
    { State = state; ReasonCode = reason; RunId ??= runId; ClaimToken = null; ClaimExpiresUtc = null; UpdatedUtc = now; }
}
