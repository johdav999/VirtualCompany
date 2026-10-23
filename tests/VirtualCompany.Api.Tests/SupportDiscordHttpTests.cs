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
    [Fact]
    public async Task Private_ticket_uses_atomic_explicit_permissions_and_privacy_drift_blocks_delivery()
    {
        JsonObject? created = null; var makePublic = false;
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
            if (makePublic) data["permission_overwrites"]![0]!["deny"] = "0";
            return Json(data);
        }));
        var api = new DiscordSupportApi(http, Options());
        var channel = await api.CreateTicketAsync(Guild, Lobby, Role, Customer, "ticket-123", "vc-support:marker", default);
        Assert.Equal(4, ((JsonArray)created!["permission_overwrites"]!).Count); Assert.Equal("1024", created["permission_overwrites"]![0]!["deny"]!.GetValue<string>());
        await api.ValidateTicketAsync(Guild, channel, Role, Customer, default); makePublic = true;
        Assert.Equal("discord_ticket_privacy_changed", (await Assert.ThrowsAsync<SupportDiscordException>(() => api.ValidateTicketAsync(Guild, channel, Role, Customer, default))).Code);
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    private static IOptionsMonitor<SupportDiscordOptions> Options() => new Monitor(new() { Enabled = true, ApplicationId = App, PublicKey = new string('a', 64), ClientSecret = "test-secret", BotToken = "test-bot", RedirectUri = "https://example.test/callback", WebBaseUrl = "https://example.test" });
    private sealed class Monitor(SupportDiscordOptions value) : IOptionsMonitor<SupportDiscordOptions>
    { public SupportDiscordOptions CurrentValue => value; public SupportDiscordOptions Get(string? name) => value; public IDisposable? OnChange(Action<SupportDiscordOptions, string?> listener) => null; }
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => handle(request); }
}
