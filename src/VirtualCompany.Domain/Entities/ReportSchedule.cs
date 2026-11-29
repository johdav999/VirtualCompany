namespace VirtualCompany.Domain.Entities;

public sealed class ReportSchedule : ICompanyOwnedEntity
{
    private ReportSchedule() { }
    public ReportSchedule(Guid id, Guid companyId, Guid ownerUserId)
    { Id = id; CompanyId = companyId; OwnerUserId = ownerUserId; }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public string Name { get; private set; } = null!;
    public string DefinitionJson { get; private set; } = null!;
    public bool Enabled { get; private set; }
    public int Version { get; private set; }
    public DateTime? NextRunUtc { get; private set; }
    public DateTime? LastRunUtc { get; private set; }
    public string? LastOutcome { get; private set; }
    public Guid ConcurrencyToken { get; private set; } = Guid.NewGuid();

    public void Configure(string name, string definitionJson, bool enabled, DateTime? nextRunUtc)
    {
        Name = name; DefinitionJson = definitionJson; Enabled = enabled; NextRunUtc = nextRunUtc;
        Version++; ConcurrencyToken = Guid.NewGuid();
    }
    public void Advance(DateTime occurrence, DateTime next, string outcome)
    {
        LastRunUtc = occurrence; NextRunUtc = next; LastOutcome = outcome; ConcurrencyToken = Guid.NewGuid();
    }
    public void RecordOutcome(string outcome) { LastOutcome = outcome; ConcurrencyToken = Guid.NewGuid(); }
    public void BlockInvalidDefinition()
    {
        Enabled = false; NextRunUtc = null; LastOutcome = "invalid_definition";
        Version++; ConcurrencyToken = Guid.NewGuid();
    }
}
