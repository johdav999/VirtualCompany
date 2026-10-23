namespace VirtualCompany.Domain.Entities;

public sealed class TestCompanySchedule : ICompanyOwnedEntity
{
    private TestCompanySchedule() { }
    public TestCompanySchedule(Guid id, Guid companyId, Guid actorUserId, long generation, string key,
        string fingerprint, string timezone, string templateKey, int templateVersion, string templateHash, DateTime now)
    {
        Id = id; CompanyId = companyId; ActorUserId = actorUserId; Generation = generation;
        IdempotencyKey = key; RequestFingerprint = fingerprint; Timezone = timezone;
        TemplateKey = templateKey; TemplateVersion = templateVersion; TemplateHash = templateHash;
        CreatedUtc = now; UpdatedUtc = now;
    }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid ActorUserId { get; private set; }
    public long Generation { get; private set; }
    public string IdempotencyKey { get; private set; } = null!;
    public string RequestFingerprint { get; private set; } = null!;
    public string Timezone { get; private set; } = null!;
    public string TemplateKey { get; private set; } = null!;
    public int TemplateVersion { get; private set; }
    public string TemplateHash { get; private set; } = null!;
    public string ScenarioKey { get; private set; } = null!;
    public int ScenarioVersion { get; private set; }
    public string ScenarioHash { get; private set; } = null!;
    public string InputJson { get; private set; } = null!;
    public DateOnly FirstDate { get; private set; }
    public TimeOnly LocalTime { get; private set; }
    public int EveryDays { get; private set; }
    public DateTime StartsUtc { get; private set; }
    public DateTime EndsUtc { get; private set; }
    public int MaximumOccurrences { get; private set; }
    public int MaximumRecordsPerOccurrence { get; private set; }
    public int MaximumRecordsPerDay { get; private set; }
    public int RecordCount { get; private set; }
    public int ReservedOccurrences { get; private set; }
    public DateTime? NextDueUtc { get; private set; }
    public string State { get; private set; } = "paused";
    public string? ReasonCode { get; private set; }
    public Guid? QuiescedByResetId { get; private set; }
    public long Version { get; private set; } = 1;
    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public void Configure(string scenarioKey, int scenarioVersion, string scenarioHash, string inputJson,
        DateOnly firstDate, TimeOnly localTime, int everyDays, DateTime startsUtc, DateTime endsUtc,
        int maximumOccurrences, int maximumRecords, int dailyMaximum, int recordCount, DateTime? nextDue, DateTime now)
    {
        ScenarioKey = scenarioKey; ScenarioVersion = scenarioVersion; ScenarioHash = scenarioHash; InputJson = inputJson;
        FirstDate = firstDate; LocalTime = localTime; EveryDays = everyDays; StartsUtc = startsUtc; EndsUtc = endsUtc;
        MaximumOccurrences = maximumOccurrences; MaximumRecordsPerOccurrence = maximumRecords;
        MaximumRecordsPerDay = dailyMaximum; RecordCount = recordCount; NextDueUtc = nextDue; Touch(now);
    }
    public void SetState(string state, DateTime now, string? reason = null) { State = state; ReasonCode = reason; Touch(now); }
    public void Advance(DateTime? next, bool reserved, DateTime now)
    {
        NextDueUtc = next;
        if (reserved) ReservedOccurrences++;
        if (next is null || ReservedOccurrences >= MaximumOccurrences) { State = "completed"; ReasonCode = "schedule_bound_reached"; }
        Touch(now);
    }
    public void Quiesce(Guid resetId, DateTime now) { QuiescedByResetId = resetId; SetState("paused", now, "reset_quiesced"); }
    private void Touch(DateTime now) { Version++; UpdatedUtc = now; }
}
