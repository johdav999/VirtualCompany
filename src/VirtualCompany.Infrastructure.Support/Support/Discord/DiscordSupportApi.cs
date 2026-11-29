using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Support;
using VirtualCompany.Shared.Contracts.Support;

namespace VirtualCompany.Infrastructure.Support;

public sealed record DiscordGuildSetup(string GuildId, string Name, string BotId, IReadOnlyList<SupportDiscordChoice> Channels, IReadOnlyList<SupportDiscordChoice> Roles);
public sealed record DiscordInstallationIdentity(string UserId, string GuildId);
public sealed record DiscordConversationMessage(string Id, string UserId, string Body, string? Nonce, bool Bot, IReadOnlyList<string> Roles, DateTime OccurredUtc, string? Revision = null, string? IntakeText = null, string? ReplyToMessageId = null);
public interface IDiscordSupportApi
{
    Task<DiscordInstallationIdentity> ExchangeAsync(string code, string? selectedGuild, CancellationToken ct);
    Task<DiscordGuildSetup> GetSetupAsync(string guild, CancellationToken ct);
    Task ValidateSettingsAsync(string guild, string channel, string? role, CancellationToken ct, bool monitorMessages = false);
    Task RegisterCommandAsync(string guild, CancellationToken ct);
    Task<string?> FindTicketAsync(string guild, string marker, CancellationToken ct);
    Task<string> CreateTicketAsync(string guild, string supportChannel, string? staffRole, string requester, string name, string marker, CancellationToken ct);
    Task ValidateTicketAsync(string guild, string channel, string? staffRole, string requester, CancellationToken ct);
    Task<IReadOnlyList<DiscordConversationMessage>> ReadMessagesAsync(string channel, string? after, CancellationToken ct);
    Task<DiscordConversationMessage?> FindReplyAsync(string channel, string nonce, DateTime sinceUtc, CancellationToken ct);
    Task<DiscordConversationMessage?> FindTicketLinkAsync(string channel, string sourceMessage, string ticketLink, DateTime sinceUtc, CancellationToken ct);
    Task<string> SendTicketLinkAsync(string channel, string sourceMessage, string body, string nonce, CancellationToken ct);
    Task<string> SendReplyAsync(string channel, string body, string nonce, CancellationToken ct);
    Task SetTicketStatusAsync(string channel, string name, CancellationToken ct);
    Task<IReadOnlyList<string>> ReadMemberRolesAsync(string guild, string user, CancellationToken ct);
}

public sealed class DiscordSupportApi(HttpClient http, IOptionsMonitor<SupportDiscordOptions> options) : IDiscordSupportApi
{
    private const ulong View = 1024, Send = 2048, History = 65536, Manage = 16, Embed = 16384;
    private const ulong ConversationAccess = View | Send | History;
    private const ulong BotTicketAccess = ConversationAccess | Manage | Embed;
    private static readonly (ulong Bit, string Key, string Label)[] TicketPermissions =
    [
        (View, "view_channel", "View Channel"),
        (History, "read_message_history", "Read Message History"),
        (Manage, "manage_channels", "Manage Channels"),
        (Send, "send_messages", "Send Messages"),
        (Embed, "embed_links", "Embed Links")
    ];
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
        var guild = token["guild"]?["id"]?.GetValue<string>();
        if (!DiscordSupportIds.Valid(guild))
            throw Error("discord_oauth_guild", "Discord did not confirm the authorised server. Start the connection again.");
        if (selectedGuild is not null && selectedGuild != guild) throw Error("discord_oauth_guild", "The selected Discord server does not match the installation.");
        var user = await UserGetAsync("users/@me", access, ct);
        var guilds = await UserGetAsync("users/@me/guilds?limit=200", access, ct) as JsonArray ?? [];
        var authorised = guilds.OfType<JsonObject>().SingleOrDefault(x => Str(x, "id") == guild);
        if (authorised is null || !(authorised["owner"]?.GetValue<bool>() == true || (Permissions(Str(authorised, "permissions")) & (8UL | 32UL)) != 0))
            throw Error("discord_guild_admin_required", "Connect a Discord server that you own or have Manage Server permission for.");
        return new(DiscordSupportIds.Require(Str(user, "id")), guild!);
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

    public async Task ValidateSettingsAsync(string guild, string channel, string? role, CancellationToken ct, bool monitorMessages = false) =>
        _ = await CheckTicketChannelAsync(guild, channel, role, monitorMessages, ct);

    private async Task<(string BotId, string? CategoryId)> CheckTicketChannelAsync(
        string guild, string channel, string? role, bool monitorMessages, CancellationToken ct)
    {
        DiscordSupportIds.Require(guild);
        DiscordSupportIds.Require(channel);
        JsonNode channelData;
        try { channelData = await BotRequestAsync(HttpMethod.Get, $"channels/{channel}", null, ct,
            notFoundCode: "discord_selected_channel_missing", forbiddenCode: "discord_selected_channel_forbidden"); }
        catch (SupportDiscordException ex) when (ex.Code == "discord_selected_channel_forbidden")
        {
            throw MissingPermissions("discord_intake_channel_access", channel, null, "channel", View);
        }
        catch (SupportDiscordException ex) when (ex.Code == "discord_selected_channel_missing")
        {
            throw Error("discord_settings_scope", "Choose a text channel from the connected Discord server.");
        }
        if (Str(channelData, "guild_id") != guild || channelData["type"]?.GetValue<int>() != 0)
            throw Error("discord_settings_scope", "Choose a text channel from the connected Discord server.");

        var bot = DiscordSupportIds.Require(Str(await GetAsync("users/@me", ct), "id"));
        var roles = (await GetAsync($"guilds/{guild}/roles", ct) as JsonArray ?? []).OfType<JsonObject>().ToArray();
        if (role is not null && (role == guild ||
            !roles.Any(x => Str(x, "id") == role && x["managed"]?.GetValue<bool>() != true)))
            throw Error("discord_settings_scope", "Choose a support staff role from the connected Discord server.");
        var member = await GetAsync($"guilds/{guild}/members/{bot}", ct);
        var botRoles = (member["roles"] as JsonArray ?? []).Select(x => x!.GetValue<string>()).Append(guild).ToHashSet();
        var permissions = roles.Where(x => botRoles.Contains(Str(x, "id"))).Aggregate(0UL, (p, r) => p | Permissions(Str(r, "permissions")));
        var parent = channelData["parent_id"]?.GetValue<string>();
        if ((permissions & 8) != 0) return (bot, parent);

        var readPermissions = monitorMessages ? View | History : View;
        var channelPermissions = ApplyOverwrites(permissions, channelData, guild, bot, botRoles);
        var missingRead = readPermissions & ~channelPermissions;
        if (missingRead != 0)
            throw MissingPermissions("discord_intake_read_permissions", channel, Str(channelData, "name"), "channel", missingRead);
        if (monitorMessages && (channelPermissions & Send) == 0)
            throw MissingPermissions("discord_intake_send_permissions", channel, Str(channelData, "name"), "channel", Send);
        var missingServer = BotTicketAccess & ~permissions;
        if (missingServer != 0)
            throw MissingPermissions("discord_bot_permissions", guild, null, "server", missingServer);

        if (parent is not null)
        {
            JsonNode category;
            try { category = await BotRequestAsync(HttpMethod.Get, $"channels/{DiscordSupportIds.Require(parent)}", null, ct,
                forbiddenCode: "discord_category_forbidden"); }
            catch (SupportDiscordException ex) when (ex.Code == "discord_category_forbidden")
            {
                throw MissingPermissions("discord_bot_permissions", parent, null, "category", View);
            }
            if (Str(category, "guild_id") != guild || category["type"]?.GetValue<int>() != 4)
                throw Error("discord_settings_scope", "Choose a text channel in the connected Discord server's support category.");
            var missingCategory = BotTicketAccess & ~ApplyOverwrites(permissions, category, guild, bot, botRoles);
            if (missingCategory != 0)
                throw MissingPermissions("discord_bot_permissions", parent, Str(category, "name"), "category", missingCategory);
        }
        return (bot, parent);
    }

    private static SupportDiscordException MissingPermissions(string code, string target, string? name, string scope, ulong missing)
    {
        var permissions = TicketPermissions.Where(x => (x.Bit & missing) != 0).ToArray();
        name = string.IsNullOrWhiteSpace(name) ? null : name;
        var location = name is null ? $"the Discord {scope}" : $"the Discord {scope} {name}";
        return new(code, $"Give the support app {string.Join(", ", permissions.Select(x => x.Label))} in {location}.",
            permissionIssue: new(target, name, scope, permissions.Select(x => x.Key).ToArray()));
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
    public async Task<string> CreateTicketAsync(string guild, string supportChannel, string? staffRole, string requester, string name, string marker, CancellationToken ct)
    {
        var (bot, category) = await CheckTicketChannelAsync(guild, supportChannel, staffRole, false, ct);
        var overwrites = new JsonArray(Overwrite(guild, 0, 0, View));
        if (staffRole is not null) overwrites.Add(Overwrite(staffRole, 0, ConversationAccess, 0));
        overwrites.Add(Overwrite(requester, 1, ConversationAccess, 0));
        overwrites.Add(Overwrite(bot, 1, BotTicketAccess, 0));
        var input = new JsonObject { ["name"] = name, ["type"] = 0, ["topic"] = marker, ["permission_overwrites"] = overwrites };
        if (category is not null) input["parent_id"] = category;
        return DiscordSupportIds.Require(Str(await WriteAsync(HttpMethod.Post, $"guilds/{guild}/channels", input, ct), "id"));
    }
    public async Task ValidateTicketAsync(string guild, string channel, string? staffRole, string requester, CancellationToken ct)
    {
        var data = await GetAsync($"channels/{DiscordSupportIds.Require(channel)}", ct);
        var bot = DiscordSupportIds.Require(Str(await GetAsync("users/@me", ct), "id"));
        var overwrites = (data["permission_overwrites"] as JsonArray ?? []).OfType<JsonObject>()
            .ToLookup(x => (Id: Str(x, "id"), Type: x["type"]?.GetValue<int>()));
        var allowed = new HashSet<(string Id, int? Type)> { (requester, 1), (bot, 1) };
        if (staffRole is not null) allowed.Add((staffRole, 0));

        bool GrantsView(JsonObject permission) => (Permissions(Str(permission, "allow")) & View) != 0;
        bool DeniesView(JsonObject permission) => (Permissions(Str(permission, "deny")) & View) != 0;
        var everyone = overwrites[(guild, 0)].ToArray();
        if (Str(data, "guild_id") != guild || data["type"]?.GetValue<int>() != 0 ||
            everyone.Length != 1 || !DeniesView(everyone[0]) ||
            allowed.Any(target => overwrites[target].Count() != 1 || overwrites[target].Any(x => !GrantsView(x) || DeniesView(x))) ||
            overwrites.Any(group => !allowed.Contains(group.Key) && group.Any(GrantsView)))
            throw Error("discord_ticket_privacy_changed", "Restore the Discord ticket's approved private access before continuing.");
    }
    public async Task<IReadOnlyList<DiscordConversationMessage>> ReadMessagesAsync(string channel, string? after, CancellationToken ct)
    {
        var suffix = after is null ? "" : "&after=" + DiscordSupportIds.Require(after);
        var data = await GetAsync($"channels/{DiscordSupportIds.Require(channel)}/messages?limit=100{suffix}", ct) as JsonArray ?? [];
        return data.OfType<JsonObject>().Select(ParseMessage).OrderBy(x => ulong.Parse(x.Id)).ToArray();
    }
    public Task<DiscordConversationMessage?> FindReplyAsync(string channel, string nonce, DateTime sinceUtc, CancellationToken ct) =>
        FindBotMessageAsync(channel, sinceUtc, message => message.Nonce == nonce, ct);

    public Task<DiscordConversationMessage?> FindTicketLinkAsync(string channel, string sourceMessage, string ticketLink, DateTime sinceUtc, CancellationToken ct) =>
        FindBotMessageAsync(channel, sinceUtc, message => message.ReplyToMessageId == sourceMessage &&
            message.Body.EndsWith("<" + ticketLink + ">", StringComparison.Ordinal), ct);

    private async Task<DiscordConversationMessage?> FindBotMessageAsync(string channel, DateTime sinceUtc,
        Func<DiscordConversationMessage, bool> matches, CancellationToken ct)
    {
        var ownBot = Str(await GetAsync("users/@me", ct), "id");
        string? before = null;
        for (var page = 0; page < 10; page++)
        {
            var suffix = before is null ? "" : "&before=" + before;
            var data = await GetAsync($"channels/{DiscordSupportIds.Require(channel)}/messages?limit=100{suffix}", ct) as JsonArray ?? [];
            var rows = data.OfType<JsonObject>().Select(ParseMessage).ToArray();
            var found = rows.SingleOrDefault(x => x.Bot && x.UserId == ownBot && matches(x));
            if (found is not null) return found;
            if (rows.Length < 100 || rows.Any(x => x.OccurredUtc < sinceUtc)) return null;
            before = rows.MinBy(x => ulong.Parse(x.Id))!.Id;
        }
        return null; // Absence is never used as permission to resend an uncertain action.
    }

    public async Task<string> SendTicketLinkAsync(string channel, string sourceMessage, string body, string nonce, CancellationToken ct)
    {
        var input = new JsonObject
        {
            ["content"] = body,
            ["nonce"] = nonce,
            ["enforce_nonce"] = true,
            ["message_reference"] = new JsonObject
            {
                ["type"] = 0,
                ["message_id"] = DiscordSupportIds.Require(sourceMessage),
                ["fail_if_not_exists"] = true
            },
            ["allowed_mentions"] = new JsonObject { ["parse"] = new JsonArray(), ["replied_user"] = true }
        };
        var response = await WriteAsync(HttpMethod.Post, $"channels/{DiscordSupportIds.Require(channel)}/messages", input, ct);
        var messageId = Str(response, "id");
        if (!DiscordSupportIds.Valid(messageId))
            throw Error("discord_transport_uncertain", "Discord did not confirm the ticket link. Check the original question for a reply.", uncertain: true);
        return messageId;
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
        ((await BotRequestAsync(HttpMethod.Get, $"guilds/{DiscordSupportIds.Require(guild)}/members/{DiscordSupportIds.Require(user)}", null, ct,
            notFoundCode: "discord_member_missing"))["roles"] as JsonArray ?? []).Select(x => x!.GetValue<string>()).ToArray();

    internal static DiscordConversationMessage ParseMessage(JsonObject data)
    {
        var author = data["author"] as JsonObject ?? new();
        var content = data["content"]?.GetValue<string>() ?? "";
        var body = content;
        var type = data["type"]?.GetValue<int>() ?? 0;
        var intakeText = data["webhook_id"] is null && type is 0 or 19 ? content : null;
        if (data["attachments"] is JsonArray attachments && attachments.Count > 0)
            body += "\n" + string.Join("\n", attachments.OfType<JsonObject>().Select(x => "[Discord attachment: " + Str(x, "filename") + "]"));
        return new(DiscordSupportIds.Require(Str(data, "id")), DiscordSupportIds.Require(Str(author, "id")), body.Length > 8000 ? body[..8000] : body,
            data["nonce"]?.ToString() ?? ReplyReference(data), author["bot"]?.GetValue<bool>() == true,
            (data["member"]?["roles"] as JsonArray ?? []).Select(x => x!.GetValue<string>()).ToArray(),
            DateTime.TryParse(Str(data, "timestamp"), null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var at) ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : DateTime.UtcNow,
            data["edited_timestamp"]?.GetValue<string>(), intakeText,
            type == 19 ? data["message_reference"]?["message_id"]?.GetValue<string>() : null);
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
    private async Task<JsonNode> BotRequestAsync(HttpMethod method, string path, JsonObject? body, CancellationToken ct,
        string? notFoundCode = null, string? forbiddenCode = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(Api, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bot", Ready().BotToken);
        request.Headers.UserAgent.ParseAdd("DiscordBot (https://virtualcompany.app, 1.0)");
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        return await ExecuteAsync(request, method != HttpMethod.Get, ct, notFoundCode, forbiddenCode);
    }
    private async Task<JsonNode> UserGetAsync(string path, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Api, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await ExecuteAsync(request, false, ct);
    }
    private async Task<JsonNode> ExecuteAsync(HttpRequestMessage request, bool write, CancellationToken ct,
        string? notFoundCode = null, string? forbiddenCode = null)
    {
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.TooManyRequests) throw Error("discord_rate_limited", "Discord is busy. The existing operation will retry after a bounded delay.", true);
                if ((int)response.StatusCode >= 500) throw Error("discord_unavailable", "Discord could not confirm the operation. Review its delivery state before retrying.", !write, write);
                var code = response.StatusCode switch
                {
                    HttpStatusCode.NotFound => notFoundCode,
                    HttpStatusCode.Forbidden => forbiddenCode,
                    _ => null
                };
                throw Error(code ?? "discord_access_refused", "Discord refused this operation. Check app installation, server membership and channel permissions, then refresh the connection.");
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
