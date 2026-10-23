namespace VirtualCompany.Domain.Entities;

public sealed class SupportDiscordDelivery : ICompanyOwnedEntity
{
    private SupportDiscordDelivery() { }
    public SupportDiscordDelivery(Guid company, Guid ticket, Guid draft, string nonce, string bodyHash, DateTime now, Guid actor, bool resolve, int caseRevision)
    { Id = Guid.NewGuid(); CompanyId = company; TicketId = ticket; DraftId = draft; Nonce = nonce; BodyHash = bodyHash; CreatedUtc = now; RequestedByUserId = actor; ResolveAfterSend = resolve; CaseRevision = caseRevision; }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid TicketId { get; private set; }
    public Guid DraftId { get; private set; }
    public string Nonce { get; private set; } = null!;
    public string BodyHash { get; private set; } = null!;
    public string State { get; private set; } = "pending";
    public string? ProviderMessageId { get; private set; }
    public string? FailureSummary { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? AttemptedUtc { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public bool ResolveAfterSend { get; private set; }
    public int CaseRevision { get; private set; }
    public void Attempt(DateTime now) { State = "attempting"; AttemptedUtc = now; }
    public void Confirm(string id) { State = "sent"; ProviderMessageId = id; FailureSummary = null; }
    public void Fail(string summary, bool ambiguous) { State = ambiguous ? "reconciliation_required" : "failed"; FailureSummary = summary; }
}
