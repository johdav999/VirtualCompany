namespace VirtualCompany.Domain.Entities;

public sealed class SupportDiscordInstallation : ICompanyOwnedEntity
{
    private SupportDiscordInstallation() { }
    public SupportDiscordInstallation(Guid company, Guid actor, string stateHash, DateTime now,
        string? expectedGuildId = null, string? requestedChannelId = null)
    {
        Id = Guid.NewGuid();
        CompanyId = company;
        ActorUserId = actor;
        StateHash = stateHash;
        ExpiresUtc = now.AddMinutes(10);
        ExpectedGuildId = expectedGuildId;
        RequestedChannelId = requestedChannelId;
    }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid ActorUserId { get; private set; }
    public string StateHash { get; private set; } = null!;
    public string? ExpectedGuildId { get; private set; }
    public string? RequestedChannelId { get; private set; }
    public DateTime ExpiresUtc { get; private set; }
    public bool Consumed { get; private set; }
    public void Consume(DateTime now)
    { if (Consumed || now > ExpiresUtc) throw new InvalidOperationException("This Discord installation link expired or was already used. Start a new connection."); Consumed = true; }
}
