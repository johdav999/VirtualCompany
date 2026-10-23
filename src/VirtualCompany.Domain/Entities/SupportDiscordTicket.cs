namespace VirtualCompany.Domain.Entities;

public sealed class SupportDiscordTicket : ICompanyOwnedEntity
{
    private SupportDiscordTicket() { }
    public SupportDiscordTicket(Guid company, Guid connection, Guid supportCase, string interaction, string requester, string staffRole, DateTime now)
    { Id = Guid.NewGuid(); CompanyId = company; ConnectionId = connection; SupportCaseId = supportCase; InteractionId = interaction; RequesterId = requester; StaffRoleId = staffRole; CreatedUtc = now; }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid ConnectionId { get; private set; }
    public Guid SupportCaseId { get; private set; }
    public string InteractionId { get; private set; } = null!;
    public string RequesterId { get; private set; } = null!;
    public string StaffRoleId { get; private set; } = null!;
    public string? ChannelId { get; private set; }
    public string ProvisionState { get; private set; } = "pending";
    public string? FailureSummary { get; private set; }
    public string? LastMessageId { get; private set; }
    public string? SyncedCaseStatus { get; private set; }
    public bool InitialDraftRequested { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? AttemptedUtc { get; private set; }
    public DateTime? LastPolledUtc { get; private set; }
    public void Attempt(DateTime now) { ProvisionState = "attempting"; AttemptedUtc = now; FailureSummary = null; }
    public void Ready(string channel) { ChannelId = channel; ProvisionState = "ready"; FailureSummary = null; }
    public void Failed(string message, bool ambiguous) { ProvisionState = ambiguous ? "reconciliation_required" : "blocked"; FailureSummary = message; }
    public void Retry() { if (ProvisionState != "blocked") throw new InvalidOperationException("Reconcile this ticket before retrying its creation."); ProvisionState = "pending"; FailureSummary = null; }
    public void Seen(string id) { if (LastMessageId is null || ulong.Parse(id) > ulong.Parse(LastMessageId)) LastMessageId = id; }
    public void StatusSynced(string status) { SyncedCaseStatus = status; }
    public void DraftRequested() => InitialDraftRequested = true;
    public void Polled(DateTime now) => LastPolledUtc = now;
}
