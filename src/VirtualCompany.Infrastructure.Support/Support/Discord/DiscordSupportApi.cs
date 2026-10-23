using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Support;
using VirtualCompany.Shared.Contracts.Support;

namespace VirtualCompany.Infrastructure.Support;

public sealed record DiscordGuildSetup(string GuildId, string Name, string BotId, IReadOnlyList<SupportDiscordChoice> Channels, IReadOnlyList<SupportDiscordChoice> Roles);
public sealed record DiscordInstallationIdentity(string UserId, string GuildId);
public sealed record DiscordConversationMessage(string Id, string UserId, string Body, string? Nonce, bool Bot, IReadOnlyList<string> Roles, DateTime OccurredUtc, string? Revision = null);
public interface IDiscordSupportApi
{
    Task<DiscordInstallationIdentity> ExchangeAsync(string code, string? selectedGuild, CancellationToken ct);
    Task<DiscordGuildSetup> GetSetupAsync(string guild, CancellationToken ct);
    Task ValidateSettingsAsync(string guild, string channel, string role, CancellationToken ct);
    Task RegisterCommandAsync(string guild, CancellationToken ct);
    Task<string?> FindTicketAsync(string guild, string marker, CancellationToken ct);
    Task<string> CreateTicketAsync(string guild, string supportChannel, string staffRole, string requester, string name, string marker, CancellationToken ct);
    Task ValidateTicketAsync(string guild, string channel, string staffRole, string requester, CancellationToken ct);
    Task<IReadOnlyList<DiscordConversationMessage>> ReadMessagesAsync(string channel, string? after, CancellationToken ct);
    Task<DiscordConversationMessage?> FindReplyAsync(string channel, string nonce, DateTime sinceUtc, CancellationToken ct);
    Task<string> SendReplyAsync(string channel, string body, string nonce, CancellationToken ct);
    Task SetTicketStatusAsync(string channel, string name, CancellationToken ct);
    Task<IReadOnlyList<string>> ReadMemberRolesAsync(string guild, string user, CancellationToken ct);
}

public sealed class DiscordSupportApi(HttpClient http, IOptionsMonitor<SupportDiscordOptions> options) : IDiscordSupportApi
{
    private const ulong View = 1024, Send = 2048, History = 65536, Manage = 16, Embed = 16384;
    private static readonly Uri Api = new("https://discord.com/api/v10/");
    public async Task<DiscordInstallationIdentity> ExchangeAsync(string code, string? selectedGuild, CancellationToken ct)
    {
        var config = Ready();
        if (string.IsNullOrWhiteSpace(code) || code.Length > 2048) throw Error("discord_oauth_invalid", "Discord did not return a valid installation code.");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Api, "oauth2/token"))
        { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["client_id"] = config.ApplicationId, ["client_secret"] = config.ClientSecret, ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = config.RedirectUri }) };
        var token = await ExecuteAsync(request, true, ct);
        var access = token["access_token"]?.GetValue<string>() ?? throw Error("discord_oauth_invalid", "Discord did not authorise this installation. Connect again.");
        var scopes = (token["scope"]?.GetValue<string>() ?? "").Split(' ');
        if (!scopes.Contains("guilds") || !scopes.Contains("identify")) throw Error("discord_oauth_scopes", "Allow server and identity access when connecting Discord.");
        var guild = DiscordSupportIds.Require(token["guild"]?["id"]?.GetValue<string>() ?? selectedGuild);
        if (selectedGuild is not null && selectedGuild != guild) throw Error("discord_oauth_guild", "The selected Discord server does not match the installation.");
        var user = await UserGetAsync("users/@me", access, ct);
        var guilds = await UserGetAsync("users/@me/guilds?limit=200", access, ct) as JsonArray ?? [];
        var authorised = guilds.OfType<JsonObject>().SingleOrDefault(x => Str(x, "id") == guild);
        if (authorised is null || !(authorised["owner"]?.GetValue<bool>() == true || (Permissions(Str(authorised, "permissions")) & (8UL | 32UL)) != 0))
            throw Error("discord_guild_admin_required", "Connect a Discord server that you own or have Manage Server permission for.");
        return new(DiscordSupportIds.Require(Str(user, "id")), guild);
    }

    public async Task<DiscordGuildSetup> GetSetupAsync(string guild, CancellationToken ct)
    {
        DiscordSupportIds.Require(guild);
        var server = await GetAsync($"guilds/{guild}", ct);
        var bot = await GetAsync("users/@me", ct);
        var channels = await GetAsync($"guilds/{guild}/channels", ct) as JsonArray ?? [];
        var roles = await GetAsync($"guilds/{guild}/roles", ct) as JsonArray ?? [];
        return new(guild, Str(server, "name"), DiscordSupportIds.Require(Str(bot, "id")),
            channels.OfType<JsonObject>().Where(x => x["type"]?.GetValue<int>() == 0).Select(x => new SupportDiscordChoice(Str(x, "id"), Str(x, "name"))).OrderBy(x => x.Name).ToArray(),
            roles.OfType<JsonObject>().Where(x => Str(x, "id") != guild && x["managed"]?.GetValue<bool>() != true).Select(x => new SupportDiscordChoice(Str(x, "id"), Str(x, "name"))).OrderBy(x => x.Name).ToArray());
    }

    public async Task ValidateSettingsAsync(string guild, string channel, string role, CancellationToken ct)
    {
        var setup = await GetSetupAsync(guild, ct);
        if (!setup.Channels.Any(x => x.Id == channel) || !setup.Roles.Any(x => x.Id == role))
            throw Error("discord_settings_scope", "Choose a support channel and staff role from this Discord server.");
        var channelData = await GetAsync($"channels/{DiscordSupportIds.Require(channel)}", ct);
        var parent = channelData["parent_id"]?.GetValue<string>();
        var permissionChannel = parent is null ? null : await GetAsync($"channels/{DiscordSupportIds.Require(parent)}", ct);
        var member = await GetAsync($"guilds/{guild}/members/{setup.BotId}", ct);
        var roles = await GetAsync($"guilds/{guild}/roles", ct) as JsonArray ?? [];
        var botRoles = (member["roles"] as JsonArray ?? []).Select(x => x!.GetValue<string>()).Append(guild).ToHashSet();
        var permissions = roles.OfType<JsonObject>().Where(x => botRoles.Contains(Str(x, "id"))).Aggregate(0UL, (p, r) => p | Permissions(Str(r, "permissions")));
        if ((permissions & 8) != 0) return;
        if (permissionChannel is not null) permissions = ApplyOverwrites(permissions, permissionChannel, guild, setup.BotId, botRoles);
        if ((permissions & (Manage | View | Send | History | Embed)) != (Manage | View | Send | History | Embed))
            throw Error("discord_bot_permissions", "Give the support app Manage Channels, View Channel, Send Messages, Embed Links and Read Message History access in the support category, then refresh.");
    }

    public async Task RegisterCommandAsync(string guild, CancellationToken ct)
    {
        var config = Ready();
        await WriteAsync(HttpMethod.Post, $"applications/{config.ApplicationId}/guilds/{DiscordSupportIds.Require(guild)}/commands",
            new JsonObject { ["name"] = "support", ["description"] = "Open a private customer support ticket", ["type"] = 1 }, ct);
    }
    public async Task<string?> FindTicketAsync(string guild, string marker, CancellationToken ct)
    {
        var channels = await GetAsync($"guilds/{DiscordSupportIds.Require(guild)}/channels", ct) as JsonArray ?? [];
        var matches = channels.OfType<JsonObject>().Where(x => x["type"]?.GetValue<int>() == 0 && x["topic"]?.GetValue<string>() == marker).ToArray();
        if (matches.Length > 1) throw Error("discord_duplicate_ticket", "More than one Discord conversation matches this ticket. Review the server before continuing.");
        return matches.SingleOrDefault() is { } match ? Str(match, "id") : null;
    }
    public async Task<string> CreateTicketAsync(string guild, string supportChannel, string staffRole, string requester, string name, string marker, CancellationToken ct)
    {
        await ValidateSettingsAsync(guild, supportChannel, staffRole, ct);
        var bot = DiscordSupportIds.Require(Str(await GetAsync("users/@me", ct), "id"));
        var source = await GetAsync($"channels/{supportChannel}", ct);
        var overwrites = new JsonArray(
            Overwrite(guild, 0, 0, View), Overwrite(staffRole, 0, View | Send | History, 0),
            Overwrite(requester, 1, View | Send | History, 0), Overwrite(bot, 1, View | Send | History | Manage | Embed, 0));
        var input = new JsonObject { ["name"] = name, ["type"] = 0, ["topic"] = marker, ["permission_overwrites"] = overwrites };
        if (source["parent_id"]?.GetValue<string>() is { } parent) input["parent_id"] = parent;
        return DiscordSupportIds.Require(Str(await WriteAsync(HttpMethod.Post, $"guilds/{guild}/channels", input, ct), "id"));
    }
    public async Task ValidateTicketAsync(string guild, string channel, string staffRole, string requester, CancellationToken ct)
    {
        var data = await GetAsync($"channels/{DiscordSupportIds.Require(channel)}", ct);
        var bot = Str(await GetAsync("users/@me", ct), "id");
        var overwrites = data["permission_overwrites"] as JsonArray ?? [];
        bool Grants(string id, int type) => overwrites.OfType<JsonObject>().Any(x => Str(x, "id") == id && x["type"]?.GetValue<int>() == type &&
            (Permissions(Str(x, "allow")) & View) != 0 && (Permissions(Str(x, "deny")) & View) == 0);
        var everyone = overwrites.OfType<JsonObject>().SingleOrDefault(x => Str(x, "id") == guild && x["type"]?.GetValue<int>() == 0);
        if (Str(data, "guild_id") != guild || data["type"]?.GetValue<int>() != 0 || everyone is null ||
            (Permissions(Str(everyone, "deny")) & View) == 0 || !Grants(staffRole, 0) || !Grants(requester, 1) || !Grants(bot, 1) ||
            overwrites.OfType<JsonObject>().Any(x => !new[] { guild, staffRole, requester, bot }.Contains(Str(x, "id")) && (Permissions(Str(x, "allow")) & View) != 0))
            throw Error("discord_ticket_privacy_changed", "This ticket's Discord permissions changed. Restore private customer and support-role access before continuing.");
    }
    public async Task<IReadOnlyList<DiscordConversationMessage>> ReadMessagesAsync(string channel, string? after, CancellationToken ct)
    {
        var suffix = after is null ? "" : "&after=" + DiscordSupportIds.Require(after);
        var data = await GetAsync($"channels/{DiscordSupportIds.Require(channel)}/messages?limit=100{suffix}", ct) as JsonArray ?? [];
        return data.OfType<JsonObject>().Select(ParseMessage).OrderBy(x => ulong.Parse(x.Id)).ToArray();
    }
    public async Task<DiscordConversationMessage?> FindReplyAsync(string channel, string nonce, DateTime sinceUtc, CancellationToken ct)
    {
        var ownBot = Str(await GetAsync("users/@me", ct), "id");
        string? before = null;
        for (var page = 0; page < 10; page++)
        {
            var suffix = before is null ? "" : "&before=" + before;
            var data = await GetAsync($"channels/{DiscordSupportIds.Require(channel)}/messages?limit=100{suffix}", ct) as JsonArray ?? [];
            var rows = data.OfType<JsonObject>().Select(ParseMessage).ToArray();
            var found = rows.SingleOrDefault(x => x.Bot && x.UserId == ownBot && x.Nonce == nonce);
            if (found is not null) return found;
            if (rows.Length < 100 || rows.Any(x => x.OccurredUtc < sinceUtc)) return null;
            before = rows.MinBy(x => ulong.Parse(x.Id))!.Id;
        }
        return null; // Absence is never used as permission to resend an uncertain action.
    }
    public async Task<string> SendReplyAsync(string channel, string body, string nonce, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body) || body.Length > 2000) throw Error("discord_reply_length", "Discord replies must contain 1–2,000 characters. Shorten the draft before approval.");
        return DiscordSupportIds.Require(Str(await WriteAsync(HttpMethod.Post, $"channels/{DiscordSupportIds.Require(channel)}/messages",
            new JsonObject { ["content"] = body, ["nonce"] = nonce, ["enforce_nonce"] = true,
                ["embeds"] = new JsonArray(new JsonObject { ["footer"] = new JsonObject { ["text"] = "Support reply reference: " + nonce } }),
                ["allowed_mentions"] = new JsonObject { ["parse"] = new JsonArray() } }, ct), "id"));
    }
    public async Task SetTicketStatusAsync(string channel, string name, CancellationToken ct) =>
        _ = await WriteAsync(HttpMethod.Patch, $"channels/{DiscordSupportIds.Require(channel)}", new JsonObject { ["name"] = name }, ct);
    public async Task<IReadOnlyList<string>> ReadMemberRolesAsync(string guild, string user, CancellationToken ct) =>
        ((await GetAsync($"guilds/{DiscordSupportIds.Require(guild)}/members/{DiscordSupportIds.Require(user)}", ct))["roles"] as JsonArray ?? []).Select(x => x!.GetValue<string>()).ToArray();

    internal static DiscordConversationMessage ParseMessage(JsonObject data)
    {
        var author = data["author"] as JsonObject ?? new();
        var body = data["content"]?.GetValue<string>() ?? "";
        if (data["attachments"] is JsonArray attachments && attachments.Count > 0)
            body += "\n" + string.Join("\n", attachments.OfType<JsonObject>().Select(x => "[Discord attachment: " + Str(x, "filename") + "]"));
        return new(DiscordSupportIds.Require(Str(data, "id")), DiscordSupportIds.Require(Str(author, "id")), body.Length > 8000 ? body[..8000] : body,
            data["nonce"]?.ToString() ?? ReplyReference(data), author["bot"]?.GetValue<bool>() == true,
            (data["member"]?["roles"] as JsonArray ?? []).Select(x => x!.GetValue<string>()).ToArray(),
            DateTime.TryParse(Str(data, "timestamp"), null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var at) ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : DateTime.UtcNow,
            data["edited_timestamp"]?.GetValue<string>());
    }
    private static string? ReplyReference(JsonObject data)
    {
        const string prefix = "Support reply reference: ";
        var text = (data["embeds"] as JsonArray)?.OfType<JsonObject>().Select(x => x["footer"]?["text"]?.GetValue<string>())
            .FirstOrDefault(x => x?.StartsWith(prefix, StringComparison.Ordinal) == true);
        var value = text?[prefix.Length..];
        return value is { Length: 24 } && value.All(Uri.IsHexDigit) ? value : null;
    }
    private SupportDiscordOptions Ready() => options.CurrentValue.Configured ? options.CurrentValue : throw Error("discord_not_configured", "A platform administrator must configure the Discord app before connecting a server.");
    private Task<JsonNode> GetAsync(string path, CancellationToken ct) => BotRequestAsync(HttpMethod.Get, path, null, ct);
    private Task<JsonNode> WriteAsync(HttpMethod method, string path, JsonObject body, CancellationToken ct) => BotRequestAsync(method, path, body, ct);
    private async Task<JsonNode> BotRequestAsync(HttpMethod method, string path, JsonObject? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, new Uri(Api, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bot", Ready().BotToken);
        request.Headers.UserAgent.ParseAdd("DiscordBot (https://virtualcompany.app, 1.0)");
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        return await ExecuteAsync(request, method != HttpMethod.Get, ct);
    }
    private async Task<JsonNode> UserGetAsync(string path, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Api, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await ExecuteAsync(request, false, ct);
    }
    private async Task<JsonNode> ExecuteAsync(HttpRequestMessage request, bool write, CancellationToken ct)
    {
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.TooManyRequests) throw Error("discord_rate_limited", "Discord is busy. The existing operation will retry after a bounded delay.", true);
                if ((int)response.StatusCode >= 500) throw Error("discord_unavailable", "Discord could not confirm the operation. Review its delivery state before retrying.", !write, write);
                throw Error("discord_access_refused", "Discord refused this operation. Check app installation, server membership and channel permissions, then refresh the connection.");
            }
            var text = await response.Content.ReadAsStringAsync(ct);
            return string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text) ?? new JsonObject();
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        { throw Error("discord_transport_uncertain", write ? "Discord did not confirm this operation. Reconcile the existing attempt before retrying." : "Discord could not be reached. Refresh the connection later.", !write, write); }
    }
    private static JsonObject Overwrite(string id, int type, ulong allow, ulong deny) => new() { ["id"] = DiscordSupportIds.Require(id), ["type"] = type, ["allow"] = allow.ToString(), ["deny"] = deny.ToString() };
    private static ulong Permissions(string value) => ulong.TryParse(value, out var p) ? p : 0;
    private static string Str(JsonNode node, string field) => node[field]?.GetValue<string>() ?? "";
    private static ulong ApplyOverwrites(ulong permissions, JsonNode channel, string guild, string bot, HashSet<string> roles)
    {
        var rows = (channel["permission_overwrites"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
        ulong Apply(ulong p, IEnumerable<JsonObject> selected) => (p & ~selected.Aggregate(0UL, (v, r) => v | Permissions(Str(r, "deny")))) | selected.Aggregate(0UL, (v, r) => v | Permissions(Str(r, "allow")));
        permissions = Apply(permissions, rows.Where(x => Str(x, "id") == guild && x["type"]?.GetValue<int>() == 0));
        permissions = Apply(permissions, rows.Where(x => Str(x, "id") != guild && roles.Contains(Str(x, "id")) && x["type"]?.GetValue<int>() == 0));
        return Apply(permissions, rows.Where(x => Str(x, "id") == bot && x["type"]?.GetValue<int>() == 1));
    }
    private static SupportDiscordException Error(string code, string summary, bool retry = false, bool uncertain = false) => new(code, summary, retry, uncertain);
}
