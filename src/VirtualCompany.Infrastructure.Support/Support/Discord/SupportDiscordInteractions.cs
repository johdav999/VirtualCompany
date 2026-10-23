using System.Data;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportDiscordInteractions(VirtualCompanyDbContext db, ISupportCaseService cases,
    ICompanyExecutionScopeFactory scopes, IOptionsMonitor<SupportDiscordOptions> options, TimeProvider clock, IServiceScopeFactory serviceScopes) : ISupportDiscordInteractions
{
    public bool Verify(ReadOnlySpan<byte> body, string signature, string timestamp)
    {
        if (body.Length > 65536 || signature.Length != 128 || options.CurrentValue.PublicKey.Length != 64 ||
            !long.TryParse(timestamp, out var seconds) || seconds < clock.GetUtcNow().ToUnixTimeSeconds() - 300 || seconds > clock.GetUtcNow().ToUnixTimeSeconds() + 300) return false;
        try
        {
            var key = new Ed25519PublicKeyParameters(Convert.FromHexString(options.CurrentValue.PublicKey), 0);
            var verifier = new Ed25519Signer(); verifier.Init(false, key);
            var prefix = Encoding.UTF8.GetBytes(timestamp); verifier.BlockUpdate(prefix, 0, prefix.Length);
            var bytes = body.ToArray(); verifier.BlockUpdate(bytes, 0, bytes.Length);
            return verifier.VerifySignature(Convert.FromHexString(signature));
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException) { return false; }
    }
    public async Task<JsonObject> ReceiveAsync(JsonObject interaction, CancellationToken ct)
    {
        // A signed provider request cannot inherit a browser's company header,
        // principal selection or already tracked tenant entities.
        using var isolated = serviceScopes.CreateScope();
        return await isolated.ServiceProvider.GetRequiredService<SupportDiscordInteractions>().ReceiveIsolatedAsync(interaction, ct);
    }
    private async Task<JsonObject> ReceiveIsolatedAsync(JsonObject interaction, CancellationToken ct)
    {
        var type = interaction["type"]?.GetValue<int>() ?? 0;
        if (type == 1) return new JsonObject { ["type"] = 1 };
        if (!options.CurrentValue.Configured || interaction["application_id"]?.GetValue<string>() != options.CurrentValue.ApplicationId)
            return Reply("Discord support is not configured. Ask the server administrator to check its connection.");
        var guild = interaction["guild_id"]?.GetValue<string>();
        if (!DiscordSupportIds.Valid(guild)) return Reply("Open support from the connected server. Direct messages are not used for support tickets.");
        var connection = await db.SupportDiscordConnections.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.GuildId == guild, ct);
        if (connection is null) return Reply("This server is not connected to customer support.");
        using var companyScope = scopes.BeginScope(connection.CompanyId);
        try { await SupportDiscordConnectionService.RequireActiveAsync(db, connection, ct); }
        catch (Exception ex) when (ex is SupportDiscordException or UnauthorizedAccessException) { return Reply("Support is currently disconnected. Ask the server administrator to reconnect it."); }
        if (interaction["channel_id"]?.GetValue<string>() != connection.SupportChannelId)
            return Reply("Use /support in the server's selected support channel to open a ticket.");
        if (type == 2 && interaction["data"]?["name"]?.GetValue<string>() == "support" || type == 3 && interaction["data"]?["custom_id"]?.GetValue<string>() == "vc-support-new")
            return Modal();
        if (type != 5 || interaction["data"]?["custom_id"]?.GetValue<string>() != "vc-support-new:v1") return Reply("That support action is not available.");
        var requester = DiscordSupportIds.Require(interaction["member"]?["user"]?["id"]?.GetValue<string>());
        if (interaction["member"]?["user"]?["bot"]?.GetValue<bool>() == true) return Reply("Bots cannot open customer support tickets.");
        var id = DiscordSupportIds.Require(interaction["id"]?.GetValue<string>());
        var components = (interaction["data"]?["components"] as JsonArray ?? []).OfType<JsonObject>()
            .SelectMany(x => x["components"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(x => x["custom_id"] is not null).ToArray();
        var fields = new Dictionary<string, string>();
        foreach (var component in components)
            if (!fields.TryAdd(component["custom_id"]!.GetValue<string>(), component["value"]?.GetValue<string>() ?? ""))
                return Reply("That support form is invalid. Open /support again.");
        var subject = fields.GetValueOrDefault("subject", "").Trim(); var body = fields.GetValueOrDefault("description", "").Trim();
        if (subject.Length is < 1 or > 200 || body.Length is < 1 or > 4000) return Reply("Enter a subject of up to 200 characters and a description of up to 4,000 characters.");
        await using var gate = await SupportDiscordCompanyLock.AcquireAsync(db, connection.CompanyId, ct, 1500);
        connection = await db.SupportDiscordConnections.IgnoreQueryFilters().SingleAsync(x => x.Id == connection.Id && x.CompanyId == connection.CompanyId, ct);
        await SupportDiscordConnectionService.RequireActiveAsync(db, connection, ct);
        var prior = await db.SupportDiscordTickets.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == connection.CompanyId && x.InteractionId == id, ct);
        if (prior is not null)
        {
            var original = await db.SupportCases.AsNoTracking().SingleAsync(x => x.Id == prior.SupportCaseId && x.CompanyId == connection.CompanyId, ct);
            if (prior.RequesterId != requester || original.Subject != subject || original.Description != body) throw new SupportDiscordException("discord_interaction_conflict", "This interaction already belongs to another support request.");
            return Reply("Your support request is already recorded. Its private conversation will appear in this server.");
        }
        if (await db.SupportDiscordTickets.IgnoreQueryFilters().CountAsync(x => x.CompanyId == connection.CompanyId && x.RequesterId == requester &&
            x.CreatedUtc > clock.GetUtcNow().UtcDateTime.AddHours(-1), ct) >= 5) return Reply("You have opened five support requests in the last hour. Continue in an existing ticket or try later.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var created = await cases.CreateCaseAsync(connection.CompanyId, Guid.Empty, new CreateSupportCaseRequest(subject, body, "Discord"), ct);
        var ticket = new SupportDiscordTicket(connection.CompanyId, connection.Id, created.Id, id, requester, connection.StaffRoleId!, clock.GetUtcNow().UtcDateTime);
        db.SupportDiscordTickets.Add(ticket);
        var supportCase = await db.SupportCases.SingleAsync(x => x.Id == created.Id && x.CompanyId == connection.CompanyId, ct);
        supportCase.MarkCustomerMessage(clock.GetUtcNow().UtcDateTime);
        db.SupportMessages.Add(new(Guid.NewGuid(), connection.CompanyId, created.Id, SupportMessageDirections.Inbound, "discord", "discord:" + requester,
            "support", body, clock.GetUtcNow().UtcDateTime, providerMessageId: "discord:interaction:" + id));
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
        return Reply("Support request " + created.CaseNumber + " received. A private ticket conversation will appear in this server. Please keep billing and account details in verified channels.");
    }
    private static JsonObject Reply(string message) => new() { ["type"] = 4, ["data"] = new JsonObject { ["content"] = message, ["flags"] = 64, ["allowed_mentions"] = new JsonObject { ["parse"] = new JsonArray() } } };
    private static JsonObject Modal() => new()
    {
        ["type"] = 9, ["data"] = new JsonObject
        {
            ["custom_id"] = "vc-support-new:v1", ["title"] = "Open a support ticket",
            ["components"] = new JsonArray(Field("subject", "What do you need help with?", 1, 200), Field("description", "Describe the issue (no account details)", 2, 4000))
        }
    };
    private static JsonObject Field(string id, string label, int style, int maximum) => new()
    { ["type"] = 1, ["components"] = new JsonArray(new JsonObject { ["type"] = 4, ["custom_id"] = id, ["label"] = label, ["style"] = style, ["required"] = true, ["max_length"] = maximum }) };
}
