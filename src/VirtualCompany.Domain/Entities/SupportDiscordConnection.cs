namespace VirtualCompany.Domain.Entities;

public sealed class SupportDiscordConnection : ICompanyOwnedEntity
{
    private SupportDiscordConnection() { }
    public SupportDiscordConnection(Guid companyId, string guildId, string guildName, Guid actorId, string discordUserId, DateTime now)
    {
        SupportEntityText.EnsureCompany(companyId);
        Id = Guid.NewGuid(); CompanyId = companyId; GuildId = guildId; GuildName = guildName;
        ConnectedByUserId = actorId; DiscordAdministratorId = discordUserId; CreatedUtc = now; UpdatedUtc = now;
    }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public string GuildId { get; private set; } = null!;
    public string GuildName { get; private set; } = null!;
    public Guid ConnectedByUserId { get; private set; }
    public string DiscordAdministratorId { get; private set; } = null!;
    public string? SupportChannelId { get; private set; }
    public string? StaffRoleId { get; private set; }
    public string? AutomaticIntakeCursor { get; private set; }
    public DateTime? AutomaticIntakeRetryUtc { get; private set; }
    public string SetupChoicesJson { get; private set; } = "{}";
    public bool Enabled { get; private set; }
    public bool CommandRegistered { get; private set; }
    public int Version { get; private set; } = 1;
    public string? FailureSummary { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public DateTime? LastSyncUtc { get; private set; }
    public void Reauthorise(Guid actor, string discordUser, string name, DateTime now)
    { ConnectedByUserId = actor; DiscordAdministratorId = discordUser; GuildName = name; FailureSummary = null; Version++; UpdatedUtc = now; }
    public void RefreshChoices(string json, DateTime now) { SetupChoicesJson = json; UpdatedUtc = now; }
    public void Configure(string channel, string? role, int version, DateTime now, bool automaticIntake, string currentMessageBoundary)
    {
        CheckVersion(version);
        if (!automaticIntake) AutomaticIntakeCursor = null;
        else if (AutomaticIntakeCursor is null || SupportChannelId != channel) AutomaticIntakeCursor = currentMessageBoundary;
        AutomaticIntakeRetryUtc = null;
        SupportChannelId = channel; StaffRoleId = role; Enabled = true;
        FailureSummary = null; Version++; UpdatedUtc = now;
    }
    public void Disable(int version, DateTime now)
    {
        CheckVersion(version); Enabled = false; Version++; UpdatedUtc = now;
        AutomaticIntakeCursor = null; AutomaticIntakeRetryUtc = null;
    }
    public void CheckpointAutomaticIntake(string messageId) { AutomaticIntakeCursor = messageId; AutomaticIntakeRetryUtc = null; }
    public void RetryAutomaticIntakeAt(DateTime retryUtc) => AutomaticIntakeRetryUtc = retryUtc;
    public void ResumeAutomaticIntake() => AutomaticIntakeRetryUtc = null;
    public void Registered(DateTime now) { CommandRegistered = true; FailureSummary = null; UpdatedUtc = now; }
    public void Synced(DateTime now) { LastSyncUtc = now; FailureSummary = null; }
    public void Failed(string summary) { FailureSummary = summary.Length > 500 ? summary[..500] : summary; }
    private void CheckVersion(int version) { if (version != Version) throw new InvalidOperationException("The Discord connection changed. Reload it before saving."); }
}
