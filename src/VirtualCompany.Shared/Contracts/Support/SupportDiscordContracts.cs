namespace VirtualCompany.Shared.Contracts.Support;

public sealed record SupportDiscordChoice(string Id, string Name);
public sealed record SupportDiscordSettings(bool Available, string? UnavailableReason, bool CanManage,
    SupportDiscordConnectionDto? Connection, IReadOnlyList<SupportDiscordChoice> Channels, IReadOnlyList<SupportDiscordChoice> StaffRoles,
    string? SuggestedChannelId = null, string? RequestedChannelId = null, string? UnavailableCode = null);
public sealed record SupportDiscordConnectionDto(Guid Id, string GuildId, string GuildName, string? SupportChannelId,
    string? StaffRoleId, bool Enabled, bool CommandRegistered, int Version, DateTime? LastSyncUtc, string? FailureSummary,
    bool AutomaticIntakeEnabled = false, bool AutomaticIntakeRetrying = false);
public sealed record SupportDiscordInstallLink(string Url);
public sealed record SupportDiscordInstallationRequest(string? ChannelUrl = null);
public sealed record ConfigureSupportDiscordRequest(string SupportChannelId, string? StaffRoleId, int Version, bool? AutomaticIntakeEnabled = null);
public sealed record SupportDiscordVersionRequest(int Version);
public sealed record SupportDiscordTicketDto(Guid Id, Guid CaseId, string State, string? ConversationUrl, string? FailureSummary,
    string? DeliveryState, string? DeliveryFailure, bool CanRetryCreation, bool CanReconcile);
