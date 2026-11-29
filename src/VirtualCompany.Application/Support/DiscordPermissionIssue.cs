namespace VirtualCompany.Application.Support;

public sealed record DiscordPermissionIssue(string ChannelId, string? ChannelName, string Scope,
    IReadOnlyList<string> MissingPermissions);
