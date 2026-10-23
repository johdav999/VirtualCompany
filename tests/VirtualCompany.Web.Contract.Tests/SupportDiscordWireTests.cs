using System.Net;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Services;
using static VirtualCompany.Api.Tests.SupportDiscordFixture;

namespace VirtualCompany.Web.Contract.Tests;

public sealed class SupportDiscordWireTests
{
    [Fact]
    public async Task Typed_client_preserves_version_ticket_recovery_and_company_boundaries_over_real_routes()
    {
        using var f = new SupportDiscordFixture(); await f.SeedCompanyAsync(); await f.ConnectAsync(); using var http = f.Client();
        var api = new SupportApiClient(http); var settings = await api.GetDiscordSettingsAsync(Company);
        Assert.True(settings.Available); Assert.Equal(Guild, settings.Connection!.GuildId); Assert.Single(settings.Channels);
        var stale = await Assert.ThrowsAsync<SupportApiException>(() => api.ConfigureDiscordAsync(Company, new(Lobby, Role, 1))); Assert.Contains("Reload", stale.Message);
        f.Discord.LoseCreationAcknowledgement = true; var caseId = await f.CreateTicketAsync(); var ticket = (await api.GetDiscordTicketAsync(Company, caseId))!;
        Assert.True(ticket.CanReconcile); ticket = await api.RecoverDiscordTicketAsync(Company, caseId);
        Assert.Equal("ready", ticket.State); Assert.Equal($"https://discord.com/channels/{Guild}/300000000000000001", ticket.ConversationUrl); Assert.Equal(1, f.Discord.Creates);
        Assert.Null(await api.GetDiscordTicketAsync(Other, caseId));
        var disabled = await api.DisconnectDiscordAsync(Company, settings.Connection.Version); Assert.False(disabled.Connection!.Enabled);
    }
}
