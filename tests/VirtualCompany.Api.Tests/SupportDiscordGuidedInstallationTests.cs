using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Shared.Contracts.Support;
using static VirtualCompany.Api.Tests.SupportDiscordFixture;

namespace VirtualCompany.Api.Tests;

public sealed class SupportDiscordGuidedInstallationTests
{
    private const string OtherGuild = "100000000000000099";
    private const string HiddenChannel = "100000000000000089";

    [Fact]
    public async Task Cancelled_authorization_returns_to_settings_for_recovery()
    {
        using var fixture = new SupportDiscordFixture();
        await fixture.SeedCompanyAsync();
        using var client = fixture.Client();
        using var response = await client.GetAsync("api/support/discord/oauth/callback?error=access_denied");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("http://localhost:5342/settings/support-discord?discord=failed", response.Headers.Location!.AbsoluteUri);
    }

    [Fact]
    public async Task Pasted_link_locks_server_and_returns_channel_for_confirmation_without_enabling_intake()
    {
        using var fixture = new SupportDiscordFixture();
        await fixture.SeedCompanyAsync();
        using var client = fixture.Client();

        var link = await StartAsync(client, $"https://discord.com/channels/{Guild}/{Lobby}");
        Assert.Equal(Guild, QueryHelpers.ParseQuery(link.Query)["guild_id"].ToString());
        Assert.Equal("true", QueryHelpers.ParseQuery(link.Query)["disable_guild_select"].ToString());
        Assert.Contains("discord=connected", (await FinishAsync(client, link, Guild)).Query);

        var first = await SettingsAsync(client);
        Assert.Equal(Lobby, first.RequestedChannelId);
        Assert.Equal(Lobby, first.SuggestedChannelId);
        Assert.Null(first.Connection!.SupportChannelId);
        Assert.False(first.Connection.Enabled);
        Assert.False(first.Connection.AutomaticIntakeEnabled);

        using var refresh = await client.PostAsync("api/support/discord/refresh", null);
        refresh.EnsureSuccessStatusCode();
        Assert.Equal(Lobby, (await refresh.Content.ReadFromJsonAsync<SupportDiscordSettings>())!.SuggestedChannelId);
        using var otherCompany = fixture.Client(company: Other);
        Assert.Null((await SettingsAsync(otherCompany)).RequestedChannelId);

        var legacy = await StartAsync(client, null);
        Assert.False(QueryHelpers.ParseQuery(legacy.Query).ContainsKey("guild_id"));
        Assert.Contains("discord=connected", (await FinishAsync(client, legacy, Guild)).Query);
        Assert.Equal(Lobby, (await SettingsAsync(client)).SuggestedChannelId);
    }

    [Fact]
    public async Task Wrong_discord_server_consumes_one_use_state_and_does_not_connect_a_company()
    {
        using var fixture = new SupportDiscordFixture();
        await fixture.SeedCompanyAsync();
        using var client = fixture.Client();

        var tamperedCallback = await StartAsync(client, $"https://discord.com/channels/{Guild}/{Lobby}");
        Assert.Contains("discord=failed", (await FinishAsync(client, tamperedCallback, OtherGuild)).Query);
        Assert.Contains("discord=failed", (await FinishAsync(client, tamperedCallback, Guild)).Query);

        // The controlled OAuth exchange returns Guild even when the query advertises OtherGuild.
        var mismatchedExchange = await StartAsync(client, $"https://discord.com/channels/{OtherGuild}/{Lobby}");
        Assert.Contains("discord=failed", (await FinishAsync(client, mismatchedExchange, OtherGuild)).Query);
        Assert.Null((await SettingsAsync(client)).Connection);
    }

    [Fact]
    public async Task Missing_channel_is_retained_for_permission_recovery_and_never_replaced_by_a_suggestion()
    {
        using var fixture = new SupportDiscordFixture();
        await fixture.SeedCompanyAsync();
        using var client = fixture.Client();

        var link = await StartAsync(client, $"https://discord.com/channels/{Guild}/{HiddenChannel}");
        Assert.Contains("discord=connected", (await FinishAsync(client, link, Guild)).Query);
        using var refresh = await client.PostAsync("api/support/discord/refresh", null);
        refresh.EnsureSuccessStatusCode();
        var settings = (await refresh.Content.ReadFromJsonAsync<SupportDiscordSettings>())!;
        Assert.Equal(HiddenChannel, settings.RequestedChannelId);
        Assert.Null(settings.SuggestedChannelId);
        Assert.Contains(settings.Channels, channel => channel.Id == Lobby);
        Assert.False(settings.Connection!.Enabled);
    }

    [Fact]
    public async Task Invalid_links_and_non_admin_cannot_create_oauth_state()
    {
        using var fixture = new SupportDiscordFixture();
        await fixture.SeedCompanyAsync();
        using var client = fixture.Client();
        using var member = fixture.Client("discord-member");
        var valid = $"https://discord.com/channels/{Guild}/{Lobby}";
        using var forbidden = await member.PostAsJsonAsync("api/support/discord/installation", new SupportDiscordInstallationRequest(valid));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        foreach (var link in new[]
        {
            $"http://discord.com/channels/{Guild}/{Lobby}",
            $"https://discord.com.example.test/channels/{Guild}/{Lobby}",
            $"https://user@discord.com/channels/{Guild}/{Lobby}",
            $"https://discord.com/channels/@me/{Lobby}",
            $"https://discord.com/channels/{Guild}/{Lobby}/123456",
            $"https://discord.com/channels/{Guild}/0",
            $"{valid}?code=injection"
        })
        {
            using var invalid = await client.PostAsJsonAsync("api/support/discord/installation", new SupportDiscordInstallationRequest(link));
            Assert.Equal(HttpStatusCode.Conflict, invalid.StatusCode);
            using var problem = await invalid.Content.ReadFromJsonAsync<JsonDocument>();
            Assert.Equal("discord_invalid_channel_link", problem!.RootElement.GetProperty("code").GetString());
        }

        Assert.False(await fixture.ExecuteDbContextAsync(db => db.SupportDiscordInstallations.IgnoreQueryFilters().AnyAsync()));
    }

    private static async Task<Uri> StartAsync(HttpClient client, string? url)
    {
        using var response = url is null
            ? await client.PostAsync("api/support/discord/installation", null)
            : await client.PostAsJsonAsync("api/support/discord/installation", new SupportDiscordInstallationRequest(url));
        response.EnsureSuccessStatusCode();
        return new((await response.Content.ReadFromJsonAsync<SupportDiscordInstallLink>())!.Url);
    }

    private static async Task<Uri> FinishAsync(HttpClient client, Uri link, string guild)
    {
        var state = QueryHelpers.ParseQuery(link.Query)["state"].ToString();
        using var response = await client.GetAsync($"api/support/discord/oauth/callback?state={state}&code=controlled-code&guild_id={guild}");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!;
    }

    private static async Task<SupportDiscordSettings> SettingsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<SupportDiscordSettings>("api/support/discord"))!;
}
