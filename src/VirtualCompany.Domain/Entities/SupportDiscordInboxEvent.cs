namespace VirtualCompany.Domain.Entities;

public sealed class SupportDiscordInboxEvent : ICompanyOwnedEntity
{
    private SupportDiscordInboxEvent() { }
    public SupportDiscordInboxEvent(Guid company, Guid ticket, string key, string message, string sender, string body, string kind, bool staff, DateTime occurred)
    { Id = Guid.NewGuid(); CompanyId = company; TicketId = ticket; EventKey = key; MessageId = message; SenderId = sender; Body = body; Kind = kind; IsStaff = staff; OccurredUtc = occurred; }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid TicketId { get; private set; }
    public string EventKey { get; private set; } = null!;
    public string MessageId { get; private set; } = null!;
    public string SenderId { get; private set; } = null!;
    public string Body { get; private set; } = null!;
    public string Kind { get; private set; } = null!;
    public bool IsStaff { get; private set; }
    public DateTime OccurredUtc { get; private set; }
    public bool Processed { get; private set; }
    public bool AgentRequested { get; private set; }
    public void Complete() => Processed = true;
    public void DraftRequested() => AgentRequested = true;
}
