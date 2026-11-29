using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Support;
using VirtualCompany.Application.Companies;
using SupportCaseStatuses = VirtualCompany.Domain.Entities.SupportCaseStatuses;
using VirtualCompany.Shared.Contracts.Support;
using static VirtualCompany.Api.Tests.SupportDiscordFixture;

namespace VirtualCompany.Api.Tests;

public sealed class SupportDiscordTests
{
    [Fact]
    public async Task Signed_ping_rejects_tampering_stale_and_malformed_signatures()
    {
        using var f = new SupportDiscordFixture(); await f.SeedCompanyAsync(); using var client = f.Client();
        var ping = new JsonObject { ["type"] = 1 };
        using var valid = Signed(ping); var ok = await client.SendAsync(valid); ok.EnsureSuccessStatusCode(); Assert.Equal(1, (await ok.Content.ReadFromJsonAsync<JsonObject>())!["type"]!.GetValue<int>());
        using var stale = Signed(ping, DateTimeOffset.UtcNow.AddMinutes(-6).ToUnixTimeSeconds()); Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(stale)).StatusCode);
        using var tampered = Signed(ping); tampered.Content = JsonContent.Create(new { type = 5 }); Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(tampered)).StatusCode);
        using var bad = Signed(ping); bad.Headers.Remove("X-Signature-Ed25519"); bad.Headers.Add("X-Signature-Ed25519", new string('z', 128)); Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(bad)).StatusCode);
    }
    [Fact]
    public async Task Admin_setup_validates_scope_versions_one_use_state_and_unique_server()
    {
        using var f = new SupportDiscordFixture(); await f.SeedCompanyAsync(); var settings = await f.ConnectAsync();
        using var owner = f.Client(); using var member = f.Client("discord-member");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("api/support/discord")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("api/support/discord/settings", new ConfigureSupportDiscordRequest("100000000000000099", Role, settings.Connection!.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("api/support/discord/settings", new ConfigureSupportDiscordRequest(Lobby, Role, 1))).StatusCode);
        var link = (await (await owner.PostAsync("api/support/discord/installation", null)).Content.ReadFromJsonAsync<SupportDiscordInstallLink>())!;
        var state = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(link.Url).Query)["state"].ToString();
        var callback = $"api/support/discord/oauth/callback?state={state}&code=code&guild_id={Guild}";
        Assert.Contains("discord=connected", (await owner.GetAsync(callback)).Headers.Location!.ToString());
        Assert.Contains("discord=failed", (await owner.GetAsync(callback)).Headers.Location!.ToString());
        using var other = f.Client(company: Other); var otherLink = (await (await other.PostAsync("api/support/discord/installation", null)).Content.ReadFromJsonAsync<SupportDiscordInstallLink>())!;
        var otherState = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(otherLink.Url).Query)["state"].ToString();
        Assert.Contains("discord=failed", (await other.GetAsync($"api/support/discord/oauth/callback?state={otherState}&code=code&guild_id={Guild}")).Headers.Location!.ToString());
        Assert.Equal(1, await f.ExecuteDbContextAsync(db => db.SupportDiscordConnections.IgnoreQueryFilters().CountAsync()));
    }
    [Fact]
    public async Task Duplicate_modal_is_one_native_case_even_with_forged_company_header()
    {
        using var f = new SupportDiscordFixture(); await f.SeedCompanyAsync(); await f.ConnectAsync(); using var client = f.Client(company: Other);
        for (var i = 0; i < 2; i++) { using var request = Signed(Intake()); (await client.SendAsync(request)).EnsureSuccessStatusCode(); }
        await f.TickAsync(); await f.TickAsync();
        await f.ExecuteDbContextAsync(async db =>
        {
            var ticket = await db.SupportDiscordTickets.IgnoreQueryFilters().SingleAsync(); Assert.Equal(SupportDiscordFixture.Company, ticket.CompanyId); Assert.Equal("ready", ticket.ProvisionState);
            var c = await db.SupportCases.IgnoreQueryFilters().SingleAsync(x => x.Id == ticket.SupportCaseId);
            Assert.Equal("Discord", c.Source); Assert.Null(c.ContactId); Assert.Null(c.CustomerCompanyId); Assert.NotNull(c.FirstResponseDueUtc);
            Assert.Equal(1, await db.SupportMessages.IgnoreQueryFilters().CountAsync(x => x.Direction == "inbound"));
            Assert.False(await db.SupportReplyDrafts.IgnoreQueryFilters().AnyAsync(x => x.Status == "approved" || x.SentUtc != null));
        });
        Assert.Equal(1, f.Discord.Creates); Assert.Equal(0, f.Discord.Posts);
        var caseId = await f.ExecuteDbContextAsync(db => db.SupportCases.IgnoreQueryFilters().Select(x => x.Id).SingleAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"api/support/discord/cases/{caseId}")).StatusCode);
        using var restricted = f.Client("discord-member"); Assert.Equal(HttpStatusCode.Forbidden, (await restricted.GetAsync($"api/support/discord/cases/{caseId}")).StatusCode);
    }
    [Fact]
    public async Task Creation_with_lost_acknowledgement_recovers_original_channel_after_restart()
    {
        using var f = new SupportDiscordFixture(); await f.SeedCompanyAsync(); await f.ConnectAsync(); f.Discord.LoseCreationAcknowledgement = true;
        var caseId = await f.CreateTicketAsync();
        Assert.Equal("reconciliation_required", await f.ExecuteDbContextAsync(db => db.SupportDiscordTickets.IgnoreQueryFilters().Select(x => x.ProvisionState).SingleAsync()));
        await f.TickAsync();
        Assert.Equal("ready", await f.ExecuteDbContextAsync(db => db.SupportDiscordTickets.IgnoreQueryFilters().Select(x => x.ProvisionState).SingleAsync())); Assert.Equal(1, f.Discord.Creates);
    }
    [Fact]
    public async Task Approve_and_send_checks_the_reviewed_version_and_queues_one_private_reply()
    {
        using var f = new SupportDiscordFixture();
        await f.SeedCompanyAsync();
        await f.ConnectAsync();
        var caseId = await f.CreateTicketAsync();
        var draft = await f.SeedReplyDraftAsync(caseId);
        var path = $"api/support/reply-drafts/{draft.Id}/approve-and-send";
        var submission = new ApproveAndSendSupportReplyDraftRequest(draft.UpdatedUtc, new(ToEmail: "ignored@example.com"));
        using var owner = f.Client();
        using var otherCompany = f.Client(company: Other);
        using var restricted = f.Client("discord-member");
        using var forbidden = await restricted.PostAsJsonAsync(path, submission);
        using var notFound = await otherCompany.PostAsJsonAsync(path, submission);
        using var stale = await owner.PostAsJsonAsync(path, submission with { ReviewedDraftUpdatedUtc = draft.UpdatedUtc.AddSeconds(-1) });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("support.reply.draft_changed", (await stale.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
        Assert.Equal(draft.Status, await f.ExecuteDbContextAsync(db => db.SupportReplyDrafts.IgnoreQueryFilters().Where(x => x.Id == draft.Id).Select(x => x.Status).SingleAsync()));

        using var queued = await owner.PostAsJsonAsync(path, submission);
        using var replayed = await owner.PostAsJsonAsync(path, submission);
        queued.EnsureSuccessStatusCode();
        replayed.EnsureSuccessStatusCode();
        var response = (await queued.Content.ReadFromJsonAsync<SupportCaseDetailResponse>())!;
        var approved = Assert.Single(response.ReplyDrafts, x => x.Id == draft.Id);
        Assert.Equal("approved", approved.Status);
        Assert.True(approved.DeliveryRequested);
        Assert.Null(approved.SentUtc);
        Assert.Equal(0, f.Discord.Posts);
        var message = await f.ExecuteDbContextAsync(async db =>
        {
            var item = await db.CompanyOutboxMessages.IgnoreQueryFilters().SingleAsync(x =>
                x.CompanyId == SupportDiscordFixture.Company && x.Topic == CompanyOutboxTopics.SupportReplyDeliveryRequested);
            return JsonSerializer.Deserialize<SupportReplyDeliveryRequestedMessage>(item.PayloadJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        });
        await f.DispatchAsync(message);
        Assert.Equal(1, f.Discord.Posts);
        Assert.Equal(draft.DraftBody, Assert.Single(f.Discord.Messages[Assert.Single(f.Discord.Tickets.Values)]).Body);
    }

    [Fact]
    public async Task Approved_native_outbox_reply_posts_once_to_pinned_ticket_and_resolves()
    {
        using var f = new SupportDiscordFixture(); await f.SeedCompanyAsync(); await f.ConnectAsync(); var caseId = await f.CreateTicketAsync();
        var message = await f.QueueReplyAsync(caseId, resolve: true); Assert.DoesNotContain("ignored", message.ToEmail);
        await f.DispatchAsync(message); await f.DispatchAsync(message); await f.TickAsync();
        Assert.Equal(1, f.Discord.Posts); Assert.StartsWith("resolved-", Assert.Single(f.Discord.Names).Value);
        await f.ExecuteDbContextAsync(async db =>
        {
            var c = await db.SupportCases.IgnoreQueryFilters().SingleAsync(x => x.Id == caseId); Assert.Equal(SupportCaseStatuses.Resolved, c.Status); Assert.NotNull(c.FirstResponseSentUtc);
            var sent = await db.SupportMessages.IgnoreQueryFilters().SingleAsync(x => x.ReplyDraftId == message.DraftId); Assert.Equal("discord", sent.Channel); Assert.Equal("discord:" + Customer, sent.Recipient);
            Assert.Equal("sent", await db.SupportDiscordDeliveries.IgnoreQueryFilters().Select(x => x.State).SingleAsync());
        });
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Lost_post_ack_reconciles_existing_post_or_stays_uncertain_never_resends(bool hidden)
    {
        using var f = new SupportDiscordFixture(); await f.SeedCompanyAsync(); await f.ConnectAsync(); var caseId = await f.CreateTicketAsync(); var message = await f.QueueReplyAsync(caseId);
        f.Discord.LosePostAcknowledgement = true; f.Discord.HidePosts = hidden;
        Assert.True((await Assert.ThrowsAsync<SupportDiscordException>(() => f.DispatchAsync(message))).Ambiguous);
        using var client = f.Client(); (await client.PostAsync($"api/support/discord/cases/{caseId}/recover", null)).EnsureSuccessStatusCode();
        Assert.Equal(hidden ? "reconciliation_required" : "sent", await f.ExecuteDbContextAsync(db => db.SupportDiscordDeliveries.IgnoreQueryFilters().Select(x => x.State).SingleAsync()));
        if (hidden) await Assert.ThrowsAsync<SupportDiscordException>(() => f.DispatchAsync(message)); else await f.DispatchAsync(message);
        Assert.Equal(1, f.Discord.Posts);
    }
    [Fact]
    public async Task Customer_gateway_and_catchup_dedupe_then_edit_invalidates_approval_and_reopens_without_resetting_sla()
    {
        using var f = new SupportDiscordFixture(); await f.SeedCompanyAsync(); await f.ConnectAsync(); var caseId = await f.CreateTicketAsync(); var queued = await f.QueueReplyAsync(caseId, resolve: true); await f.DispatchAsync(queued);
        var due = await f.ExecuteDbContextAsync(db => db.SupportCases.IgnoreQueryFilters().Select(x => x.ResolutionDueUtc).SingleAsync());
        var channel = Assert.Single(f.Discord.Messages).Key; const string id = "500000000000000001"; var at = DateTime.UtcNow;
        f.Discord.Messages[channel].Add(new(id, Customer, "I still need help", null, false, [], at));
        var gateway = Event(channel, id, Customer, "I still need help", at); await f.GatewayAsync("MESSAGE_CREATE", gateway); await f.GatewayAsync("MESSAGE_CREATE", gateway); await f.TickAsync();
        var next = await f.QueueReplyAsync(caseId);
        gateway["content"] = "The problem changed"; gateway["edited_timestamp"] = at.AddSeconds(1).ToString("O"); await f.GatewayAsync("MESSAGE_UPDATE", gateway);
        var original = f.Discord.Messages[channel].Single(x => x.Id == id);
        f.Discord.Messages[channel].Remove(original); f.Discord.Messages[channel].Add(original with { Body = "The problem changed", Revision = at.AddSeconds(1).ToString("O") });
        await Assert.ThrowsAsync<SupportDiscordException>(() => f.DispatchAsync(next));
        await f.TickAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.DispatchAsync(next)); Assert.Equal(1, f.Discord.Posts);
        await f.ExecuteDbContextAsync(async db =>
        {
            var c = await db.SupportCases.IgnoreQueryFilters().SingleAsync(x => x.Id == caseId); Assert.NotEqual(SupportCaseStatuses.Resolved, c.Status); Assert.Equal(due, c.ResolutionDueUtc);
            var m = await db.SupportMessages.IgnoreQueryFilters().SingleAsync(x => x.ProviderMessageId == "discord:message:" + id); Assert.Equal("The problem changed", m.Body); Assert.NotNull(m.ProviderUpdatedUtc);
            Assert.Equal(1, await db.SupportDiscordInboxEvents.IgnoreQueryFilters().CountAsync(x => x.MessageId == id && x.Kind == "create"));
        });
        await f.GatewayAsync("MESSAGE_DELETE", new JsonObject { ["guild_id"] = Guild, ["channel_id"] = channel, ["id"] = id }); await f.TickAsync();
        Assert.True(await f.ExecuteDbContextAsync(db => db.SupportMessages.IgnoreQueryFilters().Where(x => x.ProviderMessageId == "discord:message:" + id).Select(x => x.ProviderDeleted).SingleAsync()));
    }
    [Fact]
    public async Task Staff_posts_are_recorded_and_bot_echoes_are_ignored()
    {
        using var f = new SupportDiscordFixture(); await f.SeedCompanyAsync(); await f.ConnectAsync(); var caseId = await f.CreateTicketAsync(); var channel = Assert.Single(f.Discord.Messages).Key;
        await f.GatewayAsync("MESSAGE_CREATE", Event(channel, "500000000000000001", "100000000000000009", "A specialist is reviewing this", DateTime.UtcNow));
        var bot = Event(channel, "500000000000000002", Bot, "Echo", DateTime.UtcNow); bot["author"]!["bot"] = true; await f.GatewayAsync("MESSAGE_CREATE", bot); await f.TickAsync();
        Assert.Equal(1, await f.ExecuteDbContextAsync(db => db.SupportMessages.IgnoreQueryFilters().CountAsync(x => x.Direction == "outbound"))); Assert.Equal(0, f.Discord.Posts);
    }
    [Fact]
    public async Task Disconnect_and_provider_permission_revocation_block_posting_and_preserve_case()
    {
        using var f = new SupportDiscordFixture(); await f.SeedCompanyAsync(); var settings = await f.ConnectAsync(); var caseId = await f.CreateTicketAsync(); var message = await f.QueueReplyAsync(caseId);
        f.Discord.RefuseAccess = true; await Assert.ThrowsAsync<SupportDiscordException>(() => f.DispatchAsync(message)); Assert.Equal(0, f.Discord.Posts);
        f.Discord.RefuseAccess = false; using var client = f.Client(); (await client.PostAsJsonAsync("api/support/discord/disconnect", new SupportDiscordVersionRequest(settings.Connection!.Version))).EnsureSuccessStatusCode();
        await Assert.ThrowsAsync<SupportDiscordException>(() => f.DispatchAsync(message)); Assert.Equal(0, f.Discord.Posts); Assert.Equal(1, await f.ExecuteDbContextAsync(db => db.SupportCases.IgnoreQueryFilters().CountAsync()));
    }
    [Fact]
    public async Task Autonomous_and_oversized_replies_are_refused_before_provider_post()
    {
        using var f = new SupportDiscordFixture(); await f.SeedCompanyAsync(); await f.ConnectAsync(); var caseId = await f.CreateTicketAsync(); var message = await f.QueueReplyAsync(caseId);
        await Assert.ThrowsAsync<SupportDiscordException>(() => f.DispatchAsync(message with { Autonomous = true }));
        await Assert.ThrowsAsync<HttpRequestException>(() => f.QueueReplyAsync(caseId, new string('x', 2001))); Assert.Equal(0, f.Discord.Posts);
    }
    internal static JsonObject Event(string channel, string id, string user, string content, DateTime at) => new()
    { ["guild_id"] = Guild, ["channel_id"] = channel, ["id"] = id, ["content"] = content, ["timestamp"] = at.ToString("O"), ["author"] = new JsonObject { ["id"] = user } };

    [Fact]
    public async Task Delete_before_poll_updates_durable_create_and_ignored_messages_do_not_stall_catchup()
    {
        using var f = new SupportDiscordFixture(); await f.SeedCompanyAsync(); await f.ConnectAsync(); await f.CreateTicketAsync();
        var channel = Assert.Single(f.Discord.Messages).Key; const string deleted = "500000000000000001";
        await f.GatewayAsync("MESSAGE_CREATE", Event(channel, deleted, Customer, "Removed question", DateTime.UtcNow.AddSeconds(1)));
        await f.GatewayAsync("MESSAGE_DELETE", new JsonObject { ["guild_id"] = Guild, ["channel_id"] = channel, ["id"] = deleted });
        await f.TickAsync();
        Assert.True(await f.ExecuteDbContextAsync(db => db.SupportMessages.IgnoreQueryFilters().Where(x => x.ProviderMessageId == "discord:message:" + deleted).Select(x => x.ProviderDeleted).SingleAsync()));
        for (var i = 0; i < 100; i++) f.Discord.Messages[channel].Add(new((600000000000000000UL + (ulong)i).ToString(), "100000000000000088", "Unassigned server administrator", null, false, [], DateTime.UtcNow));
        f.Discord.Messages[channel].Add(new("600000000000000101", Customer, "Still need help", null, false, [], DateTime.UtcNow));
        await f.TickAsync(); await f.TickAsync();
        Assert.True(await f.ExecuteDbContextAsync(db => db.SupportMessages.IgnoreQueryFilters().AnyAsync(x => x.ProviderMessageId == "discord:message:600000000000000101")));
    }
}
