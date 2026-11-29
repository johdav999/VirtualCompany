using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Agents;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Support;
using VirtualCompany.Shared.Contracts.Support;
using static VirtualCompany.Api.Tests.SupportDiscordFixture;

namespace VirtualCompany.Api.Tests;

public sealed class SupportDiscordIntakeTests
{
    [Theory]
    [InlineData(false, true, "discord_intake_agent_required")]
    [InlineData(true, false, "discord_intake_ai_unavailable")]
    public async Task Starting_monitoring_requires_a_ready_support_agent_and_provider(bool seedAgent, bool aiConfigured, string expectedCode)
    {
        using var fixture = new SupportDiscordFixture(reasoning: new IntakeReasoning { IsConfigured = aiConfigured });
        if (seedAgent) await SeedAsync(fixture);
        else await fixture.SeedCompanyAsync();
        var setup = (await fixture.ConnectAsync()).Connection!;
        using var owner = fixture.Client();

        using var rejected = await owner.PostAsJsonAsync("api/support/discord/settings",
            new ConfigureSupportDiscordRequest(Lobby, null, setup.Version, true));

        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        Assert.Equal(expectedCode, (await rejected.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
        var current = (await owner.GetFromJsonAsync<SupportDiscordSettings>("api/support/discord"))!.Connection!;
        Assert.False(current.AutomaticIntakeEnabled);
        Assert.Equal(setup.Version, current.Version);
        Assert.Null((await SetAsync(owner, current.Version, false, null)).StaffRoleId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Opt_in_creates_one_private_case_and_replies_to_the_original_question_once(bool loseHandoffAcknowledgement)
    {
        var clock = new IntakeClock();
        var model = new IntakeReasoning();
        using var fixture = new SupportDiscordFixture(reasoning: model, clock: clock);
        await SeedAsync(fixture);
        var setup = (await fixture.ConnectAsync()).Connection!;
        Assert.False(setup.AutomaticIntakeEnabled);
        using var owner = fixture.Client();
        using var member = fixture.Client("discord-member");
        using var otherCompany = fixture.Client(company: Other);

        fixture.Discord.Messages[Lobby] = [Post(clock, 1, "Older customer question")];
        await MonitorAsync(fixture);
        Assert.Empty(model.Requests);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync("api/support/discord/settings",
            new ConfigureSupportDiscordRequest(Lobby, Role, setup.Version, true))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await otherCompany.PostAsJsonAsync("api/support/discord/settings",
            new ConfigureSupportDiscordRequest(Lobby, Role, setup.Version, true))).StatusCode);
        var enabled = await SetAsync(owner, setup.Version, true);
        Assert.True(enabled.AutomaticIntakeEnabled);
        var legacySave = await SetAsync(owner, enabled.Version, null);
        Assert.True(legacySave.AutomaticIntakeEnabled);

        clock.Advance();
        const string question = "Account access stopped working after the update.";
        var source = Post(clock, 7, question);
        fixture.Discord.Messages[Lobby].AddRange([
            Post(clock, 1, "Bot text", Bot, bot: true),
            Post(clock, 2, "Staff text", "100000000000000009"),
            Post(clock, 3, "", intakeText: ""),
            Post(clock, 4, "General conversation"),
            Post(clock, 5, "Needs earlier context"),
            Post(clock, 6, "Low confidence"),
            source]);
        fixture.Discord.Messages["100000000000000022"] = [Post(clock, 8, "An unrelated channel post")];
        model.Classify = input => input switch
        {
            question => Result("support", 0.96m),
            "Needs earlier context" => Result("unclear", 0.55m, "needs_clarification"),
            "Low confidence" => Result("support", 0.70m),
            _ => Result("other", 0.99m)
        };

        await MonitorAsync(fixture);
        await MonitorAsync(fixture);
        Assert.Empty(fixture.Discord.Handoffs);
        fixture.Discord.LoseHandoffAcknowledgement = loseHandoffAcknowledgement;
        await fixture.TickAsync();
        clock.Advance();
        await fixture.TickAsync();
        await MonitorAsync(fixture);
        Assert.Equal(4, model.Requests.Count);
        var classified = Assert.Single(model.Requests, request => request.Sources[0].Snippet == question);
        Assert.Equal(SupportDiscordFixture.Company, classified.CompanyId);
        Assert.Contains(classified.Sources, x => x.Type == "company_knowledge" && x.Title == "Account access help");
        Assert.Empty(classified.AllowedTools);
        Assert.Empty(classified.AllowedActionTypes);

        var caseId = await fixture.ExecuteDbContextAsync(async db =>
        {
            var ticket = await db.SupportDiscordTickets.IgnoreQueryFilters().SingleAsync();
            Assert.Equal(SupportDiscordFixture.Company, ticket.CompanyId);
            Assert.Equal(source.Id, ticket.InteractionId);
            Assert.Equal("ready", ticket.ProvisionState);
            Assert.Equal(Lobby, ticket.SourceChannelId);
            var handoff = Assert.Single(fixture.Discord.Handoffs);
            Assert.Equal((Lobby, source.Id), (handoff.Channel, handoff.SourceMessage));
            Assert.Equal("sent", ticket.HandoffState);
            Assert.Equal(handoff.Reply.Id, ticket.HandoffMessageId);
            Assert.Equal($"We’ve opened a private support ticket for you. Continue here <https://discord.com/channels/{Guild}/{ticket.ChannelId}>",
                handoff.Reply.Body);
            var supportCase = await db.SupportCases.IgnoreQueryFilters().SingleAsync();
            Assert.Equal(question, supportCase.Description);
            Assert.Null(supportCase.ContactId);
            var inbound = await db.SupportMessages.IgnoreQueryFilters().SingleAsync();
            Assert.Equal("discord:message:" + source.Id, inbound.ProviderMessageId);
            return supportCase.Id;
        });
        Assert.Equal(1, fixture.Discord.Creates);
        Assert.Equal(0, fixture.Discord.Posts);
        var delivery = await fixture.QueueReplyAsync(caseId);
        await fixture.DispatchAsync(delivery);
        Assert.Equal(1, fixture.Discord.Posts);
        var privateChannel = Assert.Single(fixture.Discord.Tickets.Values);
        var privateReply = Assert.Single(fixture.Discord.Messages[privateChannel]);
        Assert.Equal("Please use the secure account recovery page.", privateReply.Body);
        Assert.DoesNotContain(fixture.Discord.Messages[Lobby], message => message.Body == privateReply.Body);
    }

    [Fact]
    public async Task Rejected_handoff_leaves_the_private_ticket_available_for_delivery()
    {
        var clock = new IntakeClock();
        using var fixture = new SupportDiscordFixture(reasoning: new IntakeReasoning { Classify = _ => Result("support", 0.99m) }, clock: clock);
        await SeedAsync(fixture);
        var setup = (await fixture.ConnectAsync()).Connection!;
        using var owner = fixture.Client();
        await SetAsync(owner, setup.Version, true);
        clock.Advance();
        fixture.Discord.Messages[Lobby] = [Post(clock, 1, "Account access stopped working.")];
        fixture.Discord.HandoffFailure = new("discord_access_refused", "The source message could not be replied to.");

        await MonitorAsync(fixture);
        await fixture.TickAsync();
        fixture.Discord.HandoffFailure = null;
        clock.Advance();
        await fixture.TickAsync();

        var caseId = await fixture.ExecuteDbContextAsync(async db =>
        {
            var ticket = await db.SupportDiscordTickets.IgnoreQueryFilters().SingleAsync();
            Assert.Equal("ready", ticket.ProvisionState);
            Assert.Equal("blocked", ticket.HandoffState);
            Assert.Equal("discord_access_refused", ticket.HandoffFailureCode);
            Assert.Equal(1, ticket.HandoffAttemptCount);
            return ticket.SupportCaseId;
        });
        Assert.Empty(fixture.Discord.Handoffs);
        await fixture.DispatchAsync(await fixture.QueueReplyAsync(caseId));
        Assert.Single(fixture.Discord.Messages[Assert.Single(fixture.Discord.Tickets.Values)]);
    }

    [Fact]
    public async Task Unavailable_model_retries_the_same_post_and_disabling_during_classification_prevents_creation()
    {
        var clock = new IntakeClock();
        var model = new IntakeReasoning { Classify = _ => null };
        using var fixture = new SupportDiscordFixture(reasoning: model, clock: clock);
        await SeedAsync(fixture);
        var setup = (await fixture.ConnectAsync()).Connection!;
        using var owner = fixture.Client();
        var enabled = await SetAsync(owner, setup.Version, true);
        clock.Advance();
        var candidate = Post(clock, 1, "Account access stopped working.");
        fixture.Discord.Messages[Lobby] = [candidate];

        await MonitorAsync(fixture);
        await MonitorAsync(fixture);
        Assert.Single(model.Requests);
        var settings = (await owner.GetFromJsonAsync<SupportDiscordSettings>("api/support/discord"))!;
        Assert.True(settings.Connection!.AutomaticIntakeRetrying);
        Assert.Equal(0, await fixture.ExecuteDbContextAsync(db => db.SupportCases.IgnoreQueryFilters().CountAsync()));

        clock.Advance();
        model.Classify = _ => Result("support", 0.99m);
        model.BeforeResult = async () => { Assert.False((await SetAsync(owner, enabled.Version, false)).AutomaticIntakeEnabled); };
        await MonitorAsync(fixture);
        Assert.Equal(2, model.Requests.Count);
        Assert.Equal(model.Requests[0].CorrelationId, model.Requests[1].CorrelationId);
        Assert.Equal(0, await fixture.ExecuteDbContextAsync(db => db.SupportCases.IgnoreQueryFilters().CountAsync()));
    }

    private static async Task SeedAsync(SupportDiscordFixture fixture)
    {
        await fixture.SeedCompanyAsync();
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.Agents.Add(new(Guid.NewGuid(), SupportDiscordFixture.Company, "support-test", "Support agent", "Support",
                "Support", null, AgentSeniority.Senior));
            await db.SaveChangesAsync();
        });
    }

    private static Task MonitorAsync(SupportDiscordFixture fixture) =>
        fixture.ExecuteScopeAsync(scope => scope.ServiceProvider.GetRequiredService<SupportDiscordChannelIntake>().ProcessAsync(default));

    private static async Task<SupportDiscordConnectionDto> SetAsync(HttpClient client, int version, bool? enabled, string? role = Role)
    {
        using var response = await client.PostAsJsonAsync("api/support/discord/settings",
            new ConfigureSupportDiscordRequest(Lobby, role, version, enabled));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SupportDiscordSettings>())!.Connection!;
    }

    private static DiscordConversationMessage Post(IntakeClock clock, ulong offset, string body,
        string user = Customer, bool bot = false, string? intakeText = null)
    {
        var id = (ulong.Parse(DiscordSupportIds.EndOfMillisecond(clock.GetUtcNow())) - 1024 + offset).ToString();
        return new(id, user, body, null, bot, [], clock.GetUtcNow().UtcDateTime, IntakeText: intakeText ?? body);
    }

    private static JsonObject Result(string decision, decimal confidence, string state = "ready") =>
        new() { ["state"] = state, ["decision"] = decision, ["confidence"] = confidence };

    private sealed class IntakeClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance() => _now = _now.AddMinutes(2);
    }

    private sealed class IntakeReasoning : IAgentReasoningGateway
    {
        public bool IsConfigured { get; init; } = true;
        public readonly List<AgentReasoningRequest> Requests = [];
        public Func<string, JsonObject?> Classify = _ => null;
        public Func<Task>? BeforeResult;

        public async Task<AgentReasoningResult> ReasonAsync(AgentReasoningRequest request, CancellationToken cancellationToken)
        {
            JsonObject? output = null;
            if (request.CapabilityId == "support.discord_intake")
            {
                Requests.Add(request);
                if (BeforeResult is not null) await BeforeResult();
                output = Classify(request.Sources[0].Snippet);
            }
            var status = output is null ? AgentAiRunStatuses.Failed : output["state"]!.GetValue<string>() == "ready"
                ? AgentAiRunStatuses.Completed : AgentAiRunStatuses.NeedsReview;
            return new(Guid.NewGuid(), status, "1.0", "Controlled result", [], 0, [], [], [], [], StructuredResult: output);
        }

        public Task<AgentReasoningResult?> GetRunAsync(Guid companyId, Guid agentId, Guid runId, CancellationToken cancellationToken) =>
            Task.FromResult<AgentReasoningResult?>(null);
    }
}
