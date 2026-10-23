using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Support;

namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportDiscordConnectionService(VirtualCompanyDbContext db, IDiscordSupportApi api,
    IOptionsMonitor<SupportDiscordOptions> options, TimeProvider clock, IAuditEventWriter audit, ICompanyExecutionScopeFactory scopes) : ISupportDiscordConnectionService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public async Task<SupportDiscordSettings> GetAsync(Guid company, Guid actor, CancellationToken ct)
    {
        var allowed = await IsAdministratorAsync(db, company, actor, ct);
        if (!allowed) throw new UnauthorizedAccessException("Company owner or administrator access is required.");
        var eligible = await EligibleCompanyAsync(db, company, ct);
        var row = await db.SupportDiscordConnections.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == company, ct);
        var choices = row is null ? null : JsonSerializer.Deserialize<ChoiceSnapshot>(row.SetupChoicesJson, Json);
        var available = options.CurrentValue.Configured && eligible;
        return new(available, available ? null : !eligible ? "Discord support requires an ordinary company. Demo and synthetic test companies cannot connect a live Discord server." : "A platform administrator must configure the Discord app before a server can be connected.", true,
            row is null ? null : Map(row), choices?.Channels ?? [], choices?.StaffRoles ?? []);
    }
    public async Task<SupportDiscordInstallLink> StartInstallationAsync(Guid company, Guid actor, CancellationToken ct)
    {
        await RequireAdministratorAsync(db, company, actor, ct); RequireConfigured();
        if (!await EligibleCompanyAsync(db, company, ct)) throw new SupportDiscordException("discord_company_ineligible", "Use an ordinary company with a controlled Discord server; demo and synthetic test companies cannot connect.");
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        db.SupportDiscordInstallations.Add(new(company, actor, DiscordSupportIds.Hash(state), UtcNow));
        await db.SaveChangesAsync(ct);
        var config = options.CurrentValue;
        var uri = "https://discord.com/oauth2/authorize?client_id=" + config.ApplicationId + "&response_type=code&scope=" +
            Uri.EscapeDataString("bot applications.commands identify guilds") + "&permissions=85008&redirect_uri=" + Uri.EscapeDataString(config.RedirectUri) + "&state=" + state;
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
        var identity = await api.ExchangeAsync(code, guild, ct);
        var setup = await api.GetSetupAsync(identity.GuildId, ct);
        if (await db.SupportDiscordConnections.IgnoreQueryFilters().AnyAsync(x => x.GuildId == setup.GuildId && x.CompanyId != request.CompanyId, ct))
            throw new SupportDiscordException("discord_guild_already_owned", "That Discord server is already connected to another company.");
        var row = await db.SupportDiscordConnections.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == request.CompanyId, ct);
        if (row is not null && row.GuildId != setup.GuildId) throw new SupportDiscordException("discord_existing_server", "Reconnect the original server. Existing case conversations and server ownership are preserved.");
        if (row is null) { row = new(request.CompanyId, setup.GuildId, setup.Name, request.ActorUserId, identity.UserId, UtcNow); db.SupportDiscordConnections.Add(row); }
        else row.Reauthorise(request.ActorUserId, identity.UserId, setup.Name, UtcNow);
        row.RefreshChoices(JsonSerializer.Serialize(new ChoiceSnapshot(setup.Channels, setup.Roles), Json), UtcNow);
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
            row.RefreshChoices(JsonSerializer.Serialize(new ChoiceSnapshot(setup.Channels, setup.Roles), Json), UtcNow);
            if (row.Enabled) await api.ValidateSettingsAsync(row.GuildId, row.SupportChannelId!, row.StaffRoleId!, ct);
            row.Synced(UtcNow);
        }
        catch (SupportDiscordException ex) { row.Failed(ex.Message); await db.SaveChangesAsync(ct); throw; }
        await db.SaveChangesAsync(ct); return await GetAsync(company, actor, ct);
    }
    public async Task<SupportDiscordSettings> ConfigureAsync(Guid company, Guid actor, ConfigureSupportDiscordRequest input, CancellationToken ct)
    {
        await RequireAdministratorAsync(db, company, actor, ct); RequireConfigured();
        if (!await EligibleCompanyAsync(db, company, ct)) throw new UnauthorizedAccessException();
        await using var gate = await SupportDiscordCompanyLock.AcquireAsync(db, company, ct);
        var row = await ConnectionAsync(company, ct);
        await RequireAdministratorAsync(db, company, row.ConnectedByUserId, ct);
        await api.ValidateSettingsAsync(row.GuildId, DiscordSupportIds.Require(input.SupportChannelId), DiscordSupportIds.Require(input.StaffRoleId), ct);
        row.Configure(input.SupportChannelId, input.StaffRoleId, input.Version, UtcNow);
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
        if (!row.Enabled || row.SupportChannelId is null || row.StaffRoleId is null || !await EligibleCompanyAsync(db, row.CompanyId, ct))
            throw new SupportDiscordException("discord_connection_inactive", "The Discord connection is disabled or its ticket settings are incomplete.");
        await RequireAdministratorAsync(db, row.CompanyId, row.ConnectedByUserId, ct);
    }
    private Task<SupportDiscordConnection> ConnectionAsync(Guid company, CancellationToken ct) => db.SupportDiscordConnections.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company, ct);
    private DateTime UtcNow => clock.GetUtcNow().UtcDateTime;
    private void RequireConfigured() { if (!options.CurrentValue.Configured) throw new SupportDiscordException("discord_not_configured", "A platform administrator must configure the Discord app before connecting."); }
    private Task AuditAsync(Guid company, Guid actor, string action, Guid id, CancellationToken ct) => audit.WriteAsync(new(company, AuditActorTypes.Human, actor,
        "support.discord." + action, "support_discord_connection", id.ToString("D"), AuditEventOutcomes.Succeeded, "Discord support connection " + action.Replace('_', ' ') + ".", ["support", "discord"]), ct);
    private static SupportDiscordConnectionDto Map(SupportDiscordConnection row) => new(row.Id, row.GuildId, row.GuildName, row.SupportChannelId, row.StaffRoleId, row.Enabled, row.CommandRegistered, row.Version, row.LastSyncUtc, row.FailureSummary);
    private sealed record ChoiceSnapshot(IReadOnlyList<SupportDiscordChoice> Channels, IReadOnlyList<SupportDiscordChoice> StaffRoles);
}
