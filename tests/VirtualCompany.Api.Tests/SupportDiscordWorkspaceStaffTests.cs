using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Support;
using VirtualCompany.Shared.Contracts.Support;
using static VirtualCompany.Api.Tests.SupportDiscordFixture;

namespace VirtualCompany.Api.Tests;

public sealed class SupportDiscordWorkspaceStaffTests
{
    [Fact]
    public async Task Workspace_staff_can_handle_new_private_tickets_without_changing_existing_ticket_access()
    {
        const string discordStaff = "100000000000000009";
        const string existingInteraction = "200000000000000051";
        const string newInteraction = "200000000000000052";
        const string existingStaffMessage = "500000000000000051";
        const string newStaffMessage = "500000000000000052";

        using var fixture = new SupportDiscordFixture();
        await fixture.SeedCompanyAsync();
        var connected = (await fixture.ConnectAsync()).Connection!;
        var existingCase = await fixture.CreateTicketAsync(existingInteraction);

        using var owner = fixture.Client();
        using var saved = await owner.PostAsJsonAsync("api/support/discord/settings",
            new ConfigureSupportDiscordRequest(Lobby, null, connected.Version));
        saved.EnsureSuccessStatusCode();
        var settings = (await saved.Content.ReadFromJsonAsync<SupportDiscordSettings>())!;
        Assert.True(settings.Connection!.Enabled);
        Assert.Null(settings.Connection.StaffRoleId);

        var newCase = await fixture.CreateTicketAsync(newInteraction);
        var queue = (await owner.GetFromJsonAsync<SupportCaseListResponse>("api/support/cases"))!;
        Assert.Contains(queue.Items, item => item.Id == newCase);
        using var outsideWorkspace = fixture.Client(company: Other);
        using var inaccessible = await outsideWorkspace.GetAsync($"api/support/discord/cases/{newCase}");
        Assert.Equal(HttpStatusCode.NotFound, inaccessible.StatusCode);

        var channels = await fixture.ExecuteDbContextAsync(db => db.SupportDiscordTickets.IgnoreQueryFilters()
            .ToDictionaryAsync(ticket => ticket.SupportCaseId, ticket => ticket.ChannelId!));
        Assert.Equal(Role, fixture.Discord.TicketStaffRoles[channels[existingCase]]);
        Assert.Null(fixture.Discord.TicketStaffRoles[channels[newCase]]);
        await fixture.GatewayAsync("MESSAGE_CREATE", SupportDiscordTests.Event(channels[existingCase],
            existingStaffMessage, discordStaff, "Existing ticket staff update", DateTime.UtcNow));
        await fixture.GatewayAsync("MESSAGE_CREATE", SupportDiscordTests.Event(channels[newCase],
            newStaffMessage, discordStaff, "Staff update without a pinned Discord role", DateTime.UtcNow));
        await fixture.TickAsync();

        var providerMessages = await fixture.ExecuteDbContextAsync(db => db.SupportMessages.IgnoreQueryFilters()
            .Where(m => m.ProviderMessageId == "discord:message:" + existingStaffMessage ||
                m.ProviderMessageId == "discord:message:" + newStaffMessage)
            .Select(m => m.SupportCaseId).ToArrayAsync());
        Assert.Equal(existingCase, Assert.Single(providerMessages));

        const string approvedReply = "Please use the secure account recovery page.";
        var reply = await fixture.QueueReplyAsync(newCase, approvedReply);
        Assert.Equal(0, fixture.Discord.Posts);
        await fixture.DispatchAsync(reply);
        await fixture.DispatchAsync(reply);
        var posted = Assert.Single(fixture.Discord.Messages[channels[newCase]]);
        Assert.Equal(approvedReply, posted.Body);
        Assert.Equal(Bot, posted.UserId);
        Assert.Equal(1, fixture.Discord.Posts);
        Assert.Empty(fixture.Discord.Messages[channels[existingCase]]);
    }
}
