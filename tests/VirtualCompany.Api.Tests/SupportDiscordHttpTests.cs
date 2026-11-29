using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Support;
using VirtualCompany.Infrastructure.Support;
using static VirtualCompany.Api.Tests.SupportDiscordFixture;

namespace VirtualCompany.Api.Tests;

public sealed class SupportDiscordHttpTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OAuth_exchange_requires_the_server_in_Discords_token_response(bool includesGuild)
    {
        using var http = new HttpClient(new Handler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/oauth2/token"))
            {
                var token = new JsonObject { ["access_token"] = "controlled", ["scope"] = "bot applications.commands identify guilds" };
                if (includesGuild) token["guild"] = new JsonObject { ["id"] = Guild };
                return Task.FromResult(Json(token));
            }
            Assert.True(includesGuild);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            if (path.EndsWith("/users/@me")) return Task.FromResult(Json(new { id = Customer }));
            return Task.FromResult(Json(new[] { new { id = Guild, owner = true } }));
        }));
        var api = new DiscordSupportApi(http, Options());
        if (includesGuild)
            Assert.Equal(new DiscordInstallationIdentity(Customer, Guild), await api.ExchangeAsync("controlled", Guild, default));
        else
            Assert.Equal("discord_oauth_guild", (await Assert.ThrowsAsync<SupportDiscordException>(
                () => api.ExchangeAsync("controlled", Guild, default))).Code);
    }

    [Fact]
    public async Task Actual_adapter_disables_mentions_and_reconciles_durable_reference_without_nonce()
    {
        const string nonce = "aabbccddeeff001122334455"; var posts = 0;
        using var http = new HttpClient(new Handler(async request =>
        {
            Assert.Equal("discord.com", request.RequestUri!.Host); Assert.Equal("Bot", request.Headers.Authorization!.Scheme);
            if (request.Method == HttpMethod.Post)
            {
                posts++; Assert.Equal($"/api/v10/channels/{Lobby}/messages", request.RequestUri.AbsolutePath);
                var body = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
                Assert.True(body["enforce_nonce"]!.GetValue<bool>()); Assert.Equal(nonce, body["nonce"]!.GetValue<string>());
                Assert.Empty((JsonArray)body["allowed_mentions"]!["parse"]!); Assert.Contains(nonce, body["embeds"]![0]!["footer"]!["text"]!.GetValue<string>());
                return Json(new { id = "400000000000000001" });
            }
            if (request.RequestUri.AbsolutePath == "/api/v10/users/@me") return Json(new { id = Bot });
            return Json(new[] { new { id = "400000000000000001", author = new { id = Bot, bot = true }, content = "Reviewed reply @everyone", timestamp = DateTime.UtcNow.ToString("O"), embeds = new[] { new { footer = new { text = "Support reply reference: " + nonce } } } } });
        }));
        var api = new DiscordSupportApi(http, Options());
        Assert.Equal("400000000000000001", await api.SendReplyAsync(Lobby, "Reviewed reply @everyone", nonce, default));
        Assert.Equal("400000000000000001", (await api.FindReplyAsync(Lobby, nonce, DateTime.UtcNow.AddMinutes(-1), default))!.Id); Assert.Equal(1, posts);
    }
    [Theory]
    [InlineData(429, true, false)] [InlineData(403, false, false)] [InlineData(500, false, true)]
    public async Task Write_failures_are_classified_without_leaking_raw_provider_response(int code, bool retry, bool ambiguous)
    {
        using var http = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent("SECRET_PROVIDER_DETAIL") })));
        var error = await Assert.ThrowsAsync<SupportDiscordException>(() => new DiscordSupportApi(http, Options()).SendReplyAsync(Lobby, "Reviewed reply", "nonce", default));
        Assert.Equal(retry, error.Retryable); Assert.Equal(ambiguous, error.Ambiguous); Assert.DoesNotContain("SECRET", error.Message);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Private_ticket_uses_atomic_explicit_permissions_and_privacy_drift_blocks_delivery(bool discordStaff)
    {
        const string otherRole = "100000000000000011";
        var staffRole = discordStaff ? Role : null;
        JsonObject? created = null;
        Action<JsonArray>? changePermissions = null;
        using var http = new HttpClient(new Handler(async r =>
        {
            if (r.Method == HttpMethod.Post) { created = await r.Content!.ReadFromJsonAsync<JsonObject>(); return Json(new { id = "300000000000000001" }); }
            var path = r.RequestUri!.AbsolutePath;
            if (path.EndsWith("/users/@me")) return Json(new { id = Bot });
            if (path.EndsWith("/roles")) return Json(new[] { new { id = Guild, name = "everyone", permissions = "0", managed = false }, new { id = Role, name = "Support", permissions = "8", managed = false } });
            if (path.Contains("/members/")) return Json(new { roles = new[] { Role } });
            if (path.EndsWith($"/guilds/{Guild}")) return Json(new { name = "Community" });
            if (path.EndsWith($"/guilds/{Guild}/channels")) return Json(new[] { new { id = Lobby, name = "support", type = 0 } });
            if (path.EndsWith($"/channels/{Lobby}")) return Json(new { id = Lobby, guild_id = Guild, type = 0 });
            var data = (JsonObject)created!.DeepClone(); data["guild_id"] = Guild;
            changePermissions?.Invoke(data["permission_overwrites"]!.AsArray());
            return Json(data);
        }));
        var api = new DiscordSupportApi(http, Options());
        var channel = await api.CreateTicketAsync(Guild, Lobby, staffRole, Customer, "ticket-123", "vc-support:marker", default);
        var overwrites = created!["permission_overwrites"]!.AsArray();
        string[] expected = discordStaff ? [Guild, Role, Customer, Bot] : [Guild, Customer, Bot];
        Assert.Equal(expected, overwrites.Select(x => x!["id"]!.GetValue<string>()));
        Assert.Equal("1024", overwrites[0]!["deny"]!.GetValue<string>());
        await api.ValidateTicketAsync(Guild, channel, staffRole, Customer, default);

        changePermissions = rows => rows[0]!["deny"] = "0";
        await AssertPrivacyChangedAsync();
        changePermissions = rows => rows[0]!["allow"] = "1024";
        await AssertPrivacyChangedAsync();
        changePermissions = rows => rows.Add(new JsonObject { ["id"] = otherRole, ["type"] = 0, ["allow"] = "1024", ["deny"] = "0" });
        await AssertPrivacyChangedAsync();
        changePermissions = rows => rows.Add(new JsonObject { ["id"] = Customer, ["type"] = 0, ["allow"] = "1024", ["deny"] = "0" });
        await AssertPrivacyChangedAsync();

        async Task AssertPrivacyChangedAsync() =>
            Assert.Equal("discord_ticket_privacy_changed", (await Assert.ThrowsAsync<SupportDiscordException>(
                () => api.ValidateTicketAsync(Guild, channel, staffRole, Customer, default))).Code);
    }

    [Fact]
    public async Task Ticket_link_is_a_reply_to_the_source_message_and_never_falls_back_to_a_channel_post()
    {
        const string source = "200000000000000001";
        const string posted = "200000000000000002";
        const string nonce = "0188B8945D196C73513D718D";
        const string body = "Continue in your private ticket <https://discord.com/channels/100000000000000001/300000000000000001>";
        using var http = new HttpClient(new Handler(async request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal($"/api/v10/channels/{Lobby}/messages", request.RequestUri!.AbsolutePath);
            var payload = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal(body, payload["content"]!.GetValue<string>());
            Assert.Equal(source, payload["message_reference"]!["message_id"]!.GetValue<string>());
            Assert.True(payload["message_reference"]!["fail_if_not_exists"]!.GetValue<bool>());
            Assert.Empty(payload["allowed_mentions"]!["parse"]!.AsArray());
            Assert.True(payload["allowed_mentions"]!["replied_user"]!.GetValue<bool>());
            Assert.Equal(nonce, payload["nonce"]!.GetValue<string>());
            Assert.True(payload["enforce_nonce"]!.GetValue<bool>());
            return Json(new { id = posted });
        }));
        var api = new DiscordSupportApi(http, Options());
        Assert.Equal(posted, await api.SendTicketLinkAsync(Lobby, source, body, nonce, default));
    }

    [Theory]
    [InlineData("channel", "discord_intake_read_permissions", "read_message_history")]
    [InlineData("channel", "discord_intake_send_permissions", "send_messages")]
    [InlineData("category", "discord_bot_permissions", "send_messages")]
    [InlineData("server", "discord_bot_permissions", "manage_channels")]
    public async Task Setup_reports_the_permission_and_resource_that_need_attention(string scope, string code, string permission)
    {
        const string category = "100000000000000012";
        using var http = new HttpClient(new Handler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith($"/channels/{Lobby}"))
                return Task.FromResult(Json(new { id = Lobby, name = "magni-support", guild_id = Guild, type = 0,
                    parent_id = category, permission_overwrites = scope == "channel"
                        ? [Deny(permission == "send_messages" ? "2048" : "65536")] : Array.Empty<object>() }));
            if (path.EndsWith($"/channels/{category}"))
                return Task.FromResult(Json(new { id = category, name = "Support", guild_id = Guild, type = 4,
                    permission_overwrites = scope == "category" ? [Deny("2048")] : Array.Empty<object>() }));
            if (path.EndsWith("/users/@me"))
                return Task.FromResult(Json(new { id = Bot }));
            if (path.EndsWith("/roles"))
                return Task.FromResult(Json(new[] { new { id = Guild, permissions = scope == "server" ? "84992" : "85008", managed = false } }));
            if (path.Contains("/members/"))
                return Task.FromResult(Json(new { roles = Array.Empty<string>() }));
            throw new InvalidOperationException($"Unexpected Discord request {path}");
        }));
        var api = new DiscordSupportApi(http, Options());
        var error = await Assert.ThrowsAsync<SupportDiscordException>(() => api.ValidateSettingsAsync(Guild, Lobby, null, default, monitorMessages: true));
        Assert.Equal(code, error.Code);
        var issue = Assert.IsType<DiscordPermissionIssue>(error.PermissionIssue);
        Assert.Equal(scope, issue.Scope);
        Assert.Equal(scope switch { "channel" => Lobby, "category" => category, _ => Guild }, issue.ChannelId);
        Assert.Equal(scope switch { "channel" => "magni-support", "category" => "Support", _ => null }, issue.ChannelName);
        Assert.Equal(permission, Assert.Single(issue.MissingPermissions));

        object Deny(string permissions) => new { id = Guild, type = 0, allow = "0", deny = permissions };
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "discord_intake_channel_access")]
    [InlineData(HttpStatusCode.NotFound, "discord_settings_scope")]
    public async Task Setup_distinguishes_a_hidden_channel_from_one_Discord_cannot_find(HttpStatusCode status, string code)
    {
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal($"/api/v10/channels/{Lobby}", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(status));
        }));
        var api = new DiscordSupportApi(http, Options());
        var error = await Assert.ThrowsAsync<SupportDiscordException>(() => api.ValidateSettingsAsync(Guild, Lobby, null, default, monitorMessages: true));
        Assert.Equal(code, error.Code);
        if (status == HttpStatusCode.Forbidden)
        {
            var issue = Assert.IsType<DiscordPermissionIssue>(error.PermissionIssue);
            Assert.Equal(Lobby, issue.ChannelId);
            Assert.Equal("view_channel", Assert.Single(issue.MissingPermissions));
        }
        else Assert.Null(error.PermissionIssue);
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    private static IOptionsMonitor<SupportDiscordOptions> Options() => new Monitor(new() { Enabled = true, ApplicationId = App, PublicKey = new string('a', 64), ClientSecret = "test-secret", BotToken = "test-bot", RedirectUri = "https://example.test/callback", WebBaseUrl = "https://example.test" });
    private sealed class Monitor(SupportDiscordOptions value) : IOptionsMonitor<SupportDiscordOptions>
    { public SupportDiscordOptions CurrentValue => value; public SupportDiscordOptions Get(string? name) => value; public IDisposable? OnChange(Action<SupportDiscordOptions, string?> listener) => null; }
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => handle(request); }
}
