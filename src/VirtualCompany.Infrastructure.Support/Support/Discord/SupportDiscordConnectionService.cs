using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Support;

namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportDiscordConnectionService(VirtualCompanyDbContext db, IDiscordSupportApi api,
    IOptionsMonitor<SupportDiscordOptions> options, TimeProvider clock, IAuditEventWriter audit, ICompanyExecutionScopeFactory scopes,
    IAgentReasoningGateway reasoning) : ISupportDiscordConnectionService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public async Task<SupportDiscordSettings> GetAsync(Guid company, Guid actor, CancellationToken ct)
    {
        var allowed = await IsAdministratorAsync(db, company, actor, ct);
        if (!allowed) throw new UnauthorizedAccessException("Company owner or administrator access is required.");
        var eligible = await EligibleCompanyAsync(db, company, ct);
        var row = await db.SupportDiscordConnections.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == company, ct);
        var choices = row is null ? null : ReadChoices(row);
        var available = options.CurrentValue.Configured && eligible;
        return new(available, available ? null : !eligible ? "Discord support requires an ordinary company. Demo and synthetic test companies cannot connect a live Discord server." : "A platform administrator must configure the Discord app before a server can be connected.", true,
            row is null ? null : Map(row), choices?.Channels ?? [], choices?.StaffRoles ?? [],
            SuggestedChannelId: choices?.SuggestedChannelId, RequestedChannelId: choices?.RequestedChannelId,
            UnavailableCode: available ? null : eligible ? "discord_not_configured" : "discord_company_ineligible");
    }
    public async Task<SupportDiscordInstallLink> StartInstallationAsync(Guid company, Guid actor, SupportDiscordInstallationRequest? input, CancellationToken ct)
    {
        await RequireAdministratorAsync(db, company, actor, ct); RequireConfigured();
        if (!await EligibleCompanyAsync(db, company, ct)) throw new SupportDiscordException("discord_company_ineligible", "Use an ordinary company with a controlled Discord server; demo and synthetic test companies cannot connect.");
        var (guild, channel) = ParseChannelLink(input?.ChannelUrl);
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        db.SupportDiscordInstallations.Add(new(company, actor, DiscordSupportIds.Hash(state), UtcNow, guild, channel));
        await db.SaveChangesAsync(ct);
        var config = options.CurrentValue;
        var uri = "https://discord.com/oauth2/authorize?client_id=" + config.ApplicationId + "&response_type=code&scope=" +
            Uri.EscapeDataString("bot applications.commands identify guilds") + "&permissions=85008&redirect_uri=" + Uri.EscapeDataString(config.RedirectUri) + "&state=" + state;
        if (guild is not null) uri += "&guild_id=" + guild + "&disable_guild_select=true";
        return new(uri);
    }
    public async Task<Guid> CompleteInstallationAsync(string state, string code, string? guild, CancellationToken ct)
    {
        RequireConfigured();
        if (state.Length != 64 || !state.All(Uri.IsHexDigit)) throw new SupportDiscordException("discord_oauth_state", "The Discord installation link is invalid. Start again from Settings.");
        var hash = DiscordSupportIds.Hash(state);
        var found = await db.SupportDiscordInstallations.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.StateHash == hash, ct)
            ?? throw new SupportDiscordException("discord_oauth_state", "The Discord installation link is invalid. Start again from Settings.");
        using var companyScope = scopes.BeginScope(found.CompanyId);
        await using var gate = await SupportDiscordCompanyLock.AcquireAsync(db, found.CompanyId, ct);
        var request = await db.SupportDiscordInstallations.IgnoreQueryFilters().SingleAsync(x => x.Id == found.Id && x.CompanyId == found.CompanyId, ct);
        await RequireAdministratorAsync(db, request.CompanyId, request.ActorUserId, ct);
        if (!await EligibleCompanyAsync(db, request.CompanyId, ct)) throw new UnauthorizedAccessException();
        request.Consume(UtcNow); await db.SaveChangesAsync(ct);
        // One-use state is consumed before exchanging an uncertain OAuth code.
        var expectedGuild = request.ExpectedGuildId;
        if (expectedGuild is not null && guild is not null && guild != expectedGuild)
            throw GuildMismatch();
        // A guided installation requires the server from the OAuth token response. The callback query is only a hint.
        var identity = await api.ExchangeAsync(code, expectedGuild is null ? guild : null, ct);
        if (expectedGuild is not null && identity.GuildId != expectedGuild)
            throw GuildMismatch();
        var setup = await api.GetSetupAsync(identity.GuildId, ct);
        var guildLock = Guid.ParseExact(DiscordSupportIds.Hash("discord-guild:" + setup.GuildId)[..32], "N");
        await using var guildGate = await SupportDiscordCompanyLock.AcquireAsync(db, guildLock, ct);
        if (await db.SupportDiscordConnections.IgnoreQueryFilters().AnyAsync(x => x.GuildId == setup.GuildId && x.CompanyId != request.CompanyId, ct))
            throw new SupportDiscordException("discord_guild_already_owned", "That Discord server is already connected to another company.");
        var row = await db.SupportDiscordConnections.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == request.CompanyId, ct);
        if (row is not null && row.GuildId != setup.GuildId) throw new SupportDiscordException("discord_existing_server", "Reconnect the original server. Existing case conversations and server ownership are preserved.");
        if (row is null) { row = new(request.CompanyId, setup.GuildId, setup.Name, request.ActorUserId, identity.UserId, UtcNow); db.SupportDiscordConnections.Add(row); }
        else row.Reauthorise(request.ActorUserId, identity.UserId, setup.Name, UtcNow);
        SaveChoices(row, setup, request.RequestedChannelId ?? ReadChoices(row)?.RequestedChannelId);
        await AuditAsync(request.CompanyId, request.ActorUserId, "connected", row.Id, ct);
        await db.SaveChangesAsync(ct);
        return row.CompanyId;
    }
    public async Task<SupportDiscordSettings> RefreshAsync(Guid company, Guid actor, CancellationToken ct)
    {
        await RequireAdministratorAsync(db, company, actor, ct); RequireConfigured();
        await using var gate = await SupportDiscordCompanyLock.AcquireAsync(db, company, ct);
        var row = await ConnectionAsync(company, ct);
        try
        {
            var setup = await api.GetSetupAsync(row.GuildId, ct);
            SaveChoices(row, setup, ReadChoices(row)?.RequestedChannelId);
            if (row.Enabled)
            {
                var monitor = row.AutomaticIntakeCursor is not null;
                await api.ValidateSettingsAsync(row.GuildId, row.SupportChannelId!, row.StaffRoleId, ct, monitor);
                if (monitor) await RequireAutomaticIntakeAsync(company, ct);
            }
            row.ResumeAutomaticIntake();
            row.Synced(UtcNow);
        }
        catch (SupportDiscordException ex)
        {
            if (ex.Code is "discord_intake_read_permissions" or "discord_intake_send_permissions" or "discord_intake_channel_access"
                or "discord_intake_agent_required" or "discord_intake_ai_unavailable")
                row.RetryAutomaticIntakeAt(UtcNow.AddMinutes(1));
            else row.Failed(ex.Message);
            await db.SaveChangesAsync(ct);
            throw;
        }
        await db.SaveChangesAsync(ct); return await GetAsync(company, actor, ct);
    }
    public async Task<SupportDiscordSettings> ConfigureAsync(Guid company, Guid actor, ConfigureSupportDiscordRequest input, CancellationToken ct)
    {
        await RequireAdministratorAsync(db, company, actor, ct); RequireConfigured();
        if (!await EligibleCompanyAsync(db, company, ct)) throw new UnauthorizedAccessException();
        await using var gate = await SupportDiscordCompanyLock.AcquireAsync(db, company, ct);
        var row = await ConnectionAsync(company, ct);
        await RequireAdministratorAsync(db, company, row.ConnectedByUserId, ct);
        var monitor = input.AutomaticIntakeEnabled ?? (row.AutomaticIntakeCursor is not null);
        var channel = DiscordSupportIds.Require(input.SupportChannelId);
        var role = string.IsNullOrWhiteSpace(input.StaffRoleId) ? null : DiscordSupportIds.Require(input.StaffRoleId);
        await api.ValidateSettingsAsync(row.GuildId, channel, role, ct, monitor);
        if (monitor) await RequireAutomaticIntakeAsync(company, ct);
        var now = clock.GetUtcNow();
        row.Configure(channel, role, input.Version, now.UtcDateTime, monitor, DiscordSupportIds.EndOfMillisecond(now));
        if (ReadChoices(row) is { RequestedChannelId: not null } choices)
            row.RefreshChoices(JsonSerializer.Serialize(choices with { RequestedChannelId = null, SuggestedChannelId = null }, Json), now.UtcDateTime);
        await AuditAsync(company, actor, "settings_saved", row.Id, ct); await db.SaveChangesAsync(ct);
        return await GetAsync(company, actor, ct);
    }
    public async Task<SupportDiscordSettings> DisconnectAsync(Guid company, Guid actor, int version, CancellationToken ct)
    {
        await RequireAdministratorAsync(db, company, actor, ct);
        await using var gate = await SupportDiscordCompanyLock.AcquireAsync(db, company, ct);
        var row = await ConnectionAsync(company, ct); row.Disable(version, UtcNow);
        await AuditAsync(company, actor, "disconnected", row.Id, ct); await db.SaveChangesAsync(ct);
        return await GetAsync(company, actor, ct);
    }
    public string CallbackDestination(Guid? company, bool success) => options.CurrentValue.WebBaseUrl.TrimEnd('/') +
        "/settings/support-discord" + (company is null ? "?" : "?companyId=" + company.Value.ToString("D") + "&") + "discord=" + (success ? "connected" : "failed");
    internal static Task<bool> IsAdministratorAsync(VirtualCompanyDbContext db, Guid company, Guid actor, CancellationToken ct) =>
        db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == company && x.UserId == actor && x.Status == CompanyMembershipStatus.Active &&
            (x.Role == CompanyMembershipRole.Owner || x.Role == CompanyMembershipRole.Admin), ct);
    internal static async Task RequireAdministratorAsync(VirtualCompanyDbContext db, Guid company, Guid actor, CancellationToken ct)
    { if (actor == Guid.Empty || !await IsAdministratorAsync(db, company, actor, ct)) throw new UnauthorizedAccessException("Current company owner or administrator access is required."); }
    internal static Task<bool> EligibleCompanyAsync(VirtualCompanyDbContext db, Guid company, CancellationToken ct) =>
        db.Companies.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.Id == company && !x.IsDemoTenant && !x.IsTestCompany, ct);
    internal static async Task RequireActiveAsync(VirtualCompanyDbContext db, SupportDiscordConnection row, CancellationToken ct)
    {
        if (!row.Enabled || row.SupportChannelId is null || !await EligibleCompanyAsync(db, row.CompanyId, ct))
            throw new SupportDiscordException("discord_connection_inactive", "The Discord connection is disabled or its ticket settings are incomplete.");
        await RequireAdministratorAsync(db, row.CompanyId, row.ConnectedByUserId, ct);
    }

    private async Task RequireAutomaticIntakeAsync(Guid company, CancellationToken ct)
    {
        if (!await SupportDiscordQuestionClassifier.ActiveAgents(db, company).AnyAsync(ct))
            throw new SupportDiscordException("discord_intake_agent_required", "Activate a Support agent in this workspace, then check again.");
        if (!reasoning.IsConfigured)
            throw new SupportDiscordException("discord_intake_ai_unavailable", "Automatic intake is unavailable. Contact Virtual Company support, then check again.");
    }
    private Task<SupportDiscordConnection> ConnectionAsync(Guid company, CancellationToken ct) => db.SupportDiscordConnections.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company, ct);
    private DateTime UtcNow => clock.GetUtcNow().UtcDateTime;
    private void RequireConfigured() { if (!options.CurrentValue.Configured) throw new SupportDiscordException("discord_not_configured", "A platform administrator must configure the Discord app before connecting."); }
    private Task AuditAsync(Guid company, Guid actor, string action, Guid id, CancellationToken ct) => audit.WriteAsync(new(company, AuditActorTypes.Human, actor,
        "support.discord." + action, "support_discord_connection", id.ToString("D"), AuditEventOutcomes.Succeeded, "Discord support connection " + action.Replace('_', ' ') + ".", ["support", "discord"]), ct);
    private static SupportDiscordConnectionDto Map(SupportDiscordConnection row) => new(row.Id, row.GuildId, row.GuildName, row.SupportChannelId, row.StaffRoleId, row.Enabled, row.CommandRegistered, row.Version, row.LastSyncUtc, row.FailureSummary,
        row.AutomaticIntakeCursor is not null, row.AutomaticIntakeRetryUtc is not null);
    private static (string? Guild, string? Channel) ParseChannelLink(string? value)
    {
        var link = value?.Trim();
        if (string.IsNullOrEmpty(link)) return (null, null);
        if (link.EndsWith('/')) link = link[..^1];
        if (link.Length <= 256 && Uri.TryCreate(link, UriKind.Absolute, out var uri) &&
            uri.Host is "discord.com" or "www.discord.com" or "ptb.discord.com" or "canary.discord.com" &&
            uri.AbsolutePath.Split('/') is ["", "channels", var guild, var channel] &&
            DiscordSupportIds.Valid(guild) && DiscordSupportIds.Valid(channel) &&
            string.Equals(link, $"https://{uri.Host}/channels/{guild}/{channel}", StringComparison.OrdinalIgnoreCase))
            return (guild, channel);

        throw new SupportDiscordException("discord_invalid_channel_link", "Paste a Discord server text channel link copied from Discord.");
    }

    private static SupportDiscordException GuildMismatch() =>
        new("discord_oauth_guild", "The authorised Discord server does not match the channel link. Connect again from the desired channel.");

    private static ChoiceSnapshot? ReadChoices(SupportDiscordConnection row) =>
        JsonSerializer.Deserialize<ChoiceSnapshot>(row.SetupChoicesJson, Json);

    private void SaveChoices(SupportDiscordConnection row, DiscordGuildSetup setup, string? requestedChannelId)
    {
        var channels = setup.Channels;
        var suggestion = requestedChannelId;
        if (requestedChannelId is not null)
        {
            if (!channels.Any(choice => choice.Id == requestedChannelId)) suggestion = null;
        }
        else
        {
            var matches = channels.Where(choice => string.Equals(choice.Name, "support", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(choice.Name, "customer-support", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            suggestion = matches.Length == 1 ? matches[0].Id : null;
        }

        row.RefreshChoices(JsonSerializer.Serialize(new ChoiceSnapshot(channels, setup.Roles, suggestion, requestedChannelId), Json), UtcNow);
    }

    private sealed record ChoiceSnapshot(IReadOnlyList<SupportDiscordChoice> Channels, IReadOnlyList<SupportDiscordChoice> StaffRoles,
        string? SuggestedChannelId = null, string? RequestedChannelId = null);
}
