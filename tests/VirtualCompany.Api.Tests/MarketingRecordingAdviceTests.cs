using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Auditing;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Sales;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Api.Tests;

public sealed partial class MarketingRecordingAdviceTests
{
    [Fact]
    public async Task Plan_requires_marketing_access_and_returns_validated_capture_preset()
    {
        var fixture = new Fixture("""
            {"shots":[{"title":"Opening","direction":"Show the player entering the garden.","durationSeconds":10},
            {"title":"Feature","direction":"Solve the garden puzzle.","durationSeconds":20}]}
            """);

        var plan = await fixture.Service.PlanAsync(fixture.Company, fixture.Agent, fixture.User,
            new("Make a 30-second gameplay trailer"), default);

        Assert.Equal(30, plan.Shots.Sum(shot => shot.DurationSeconds));
        Assert.Equal(new MarketingRecordingPreset(30, "portrait", true, 1920, 1080, 60), plan.Preset);
        var reason = Assert.Single(fixture.Requests);
        Assert.Equal(fixture.User, reason.ActorUserId);
        Assert.Equal(AgentCapabilityIds.MarketingPlanning, reason.CapabilityId);
        Assert.Empty(reason.AllowedTools);
        Assert.False(reason.RetainStructuredSummary);
    }

    [Fact]
    public async Task Cut_sends_frames_as_transient_image_evidence_and_keeps_source_and_edit_timings_distinct()
    {
        var fixture = new Fixture("""
            {"segments":[{"startMs":6000,"endMs":9000,"reason":"Marker and sampled frame"},
            {"startMs":0,"endMs":2000,"reason":"Title moment"}],"narrationScript":"Welcome to the garden.",
            "captions":[{"startMs":3000,"endMs":4800,"text":"Visit the garden"}]}
            """);
        // Header-only test evidence with a bounded 32 × 16 frame; no image decoder runs on the server.
        byte[] jpeg = [0xff, 0xd8, 0xff, 0xc0, 0, 11, 8, 0, 16, 0, 32, 1, 1, 0x11, 0, 0xff, 0xd9];
        var input = new MarketingRecordingCutRequest(Guid.NewGuid(), "A short demo", 15_000, 5,
            "landscape", [new(7000, "Puzzle solved")], "Welcome to the garden.", [new(7000, Convert.ToBase64String(jpeg))]);

        var cut = await fixture.Service.RecommendCutAsync(fixture.Company, fixture.Agent, fixture.User, input, default);

        Assert.Equal([6000L, 0L], cut.Segments.Select(clip => clip.StartMs));
        Assert.Equal(4800L, Assert.Single(cut.Captions).EndMs);
        var reason = Assert.Single(fixture.Requests);
        var image = Assert.Single(reason.PreviewImages!);
        Assert.Equal(jpeg, image.Jpeg.ToArray());
        Assert.Contains(reason.Sources, source => source.Id == image.SourceId && source.Snippet.Contains("7000"));
        Assert.Contains(reason.Sources, source => source.Type == "recording_transcript");
        Assert.DoesNotContain(reason.Sources, source => source.Snippet.Contains(Convert.ToBase64String(jpeg)));
        Assert.False(reason.RetainStructuredSummary);
    }

    [Theory]
    [InlineData(-1, 4000, 3500, 4300)]
    [InlineData(0, 4000, 3500, 4300)]
    [InlineData(0, 4000, 5000, 17000)]
    [InlineData(0, 4000, 5000, 7000)]
    public async Task Invalid_source_intervals_never_become_an_edit(long firstStart, long firstEnd, long secondStart, long secondEnd)
    {
        var fixture = new Fixture($$$"""
            {"segments":[{"startMs":{{{firstStart}}},"endMs":{{{firstEnd}}},"reason":"First"},
            {"startMs":{{{secondStart}}},"endMs":{{{secondEnd}}},"reason":"Second"}],"narrationScript":"","captions":[]}
            """);
        var input = new MarketingRecordingCutRequest(Guid.NewGuid(), "A short demo", 15_000, 5, "portrait", [new(1000)]);
        var error = await Assert.ThrowsAsync<MarketingRecordingAdviceException>(() => fixture.Service.RecommendCutAsync(
            fixture.Company, fixture.Agent, fixture.User, input, default));
        Assert.Equal(MarketingRecordingAdviceException.UnusableDraft, error.Code);
    }

    [Fact]
    public async Task Malformed_preview_is_rejected_before_handing_evidence_to_the_provider()
    {
        var fixture = new Fixture("{}");
        var input = new MarketingRecordingCutRequest(Guid.NewGuid(), "A short demo", 15000, 5,
            "portrait", [new(1000)], Frames: [new(1000, "not-a-jpeg")]);
        var error = await Assert.ThrowsAsync<MarketingRecordingAdviceException>(() => fixture.Service.RecommendCutAsync(
            fixture.Company, fixture.Agent, fixture.User, input, default));
        Assert.Equal(MarketingRecordingAdviceException.InvalidInput, error.Code);
        Assert.Empty(fixture.Requests);
    }

    [Fact]
    public async Task Analysis_and_speech_endpoints_deny_unavailable_agent_and_foreign_company()
    {
        using var factory = new TestWebApplicationFactory(new WeeklyWorkspaceFixture.Clock());
        var company = await WeeklyWorkspaceFixture.Seed(factory);
        var maya = Guid.NewGuid();
        var foreignMaya = Guid.NewGuid();
        await factory.SeedAsync(db =>
        {
            db.Agents.AddRange(Maya(maya, company.Company), Maya(foreignMaya, company.Foreign));
            return Task.CompletedTask;
        });
        var invalidPlan = new MarketingRecordingPlanRequest("");
        using var owner = MarketingManagementFixture.Client(factory, company.Company);
        owner.DefaultRequestHeaders.AcceptLanguage.ParseAdd("sv-SE");
        using var invalid = await owner.PostAsJsonAsync($"/api/marketing/recordings/agents/{maya:D}/plan", invalidPlan);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("Kontrollera", await invalid.Content.ReadAsStringAsync());
        using var foreign = await owner.PostAsJsonAsync($"/api/marketing/recordings/agents/{foreignMaya:D}/plan", invalidPlan);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        var critique = new MarketingRenderCritiqueRequest(Guid.NewGuid(), new string('a',64), "Review", null, "sv", true);
        using var inaccessibleCritique = await owner.PostAsJsonAsync($"/api/marketing/recordings/agents/{foreignMaya:D}/critique", critique);
        Assert.Equal(HttpStatusCode.NotFound, inaccessibleCritique.StatusCode);
        using var refused = await owner.PostAsJsonAsync($"/api/marketing/recordings/agents/{maya:D}/critique", critique with {AcceptsFrameTransfer=false});
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var refusal = await refused.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Contains("Godkänn", refusal!["detail"]!.GetValue<string>());
        using var foreignCompany = MarketingManagementFixture.Client(factory, company.Foreign);
        using var inaccessible = await foreignCompany.GetAsync($"/api/marketing/recordings/agents/{foreignMaya:D}/narration");
        Assert.Equal(HttpStatusCode.Forbidden, inaccessible.StatusCode);
        using var configuration = await owner.GetAsync($"/api/marketing/recordings/agents/{maya:D}/narration");
        Assert.Equal(HttpStatusCode.OK, configuration.StatusCode);
        Assert.False((await configuration.Content.ReadFromJsonAsync<MarketingRecordingNarrationConfiguration>())!.Enabled);
    }

    [Fact]
    public async Task Narration_requires_explicit_review_and_persists_a_receipt_without_storing_the_script()
    {
        var fixture = new Fixture("{}");
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;
        await using var db = new VirtualCompanyDbContext(options);
        var speech = new Speech();
        var service = new MarketingRecordingNarrationService(fixture, speech, new AuditEventWriter(db),
            Options.Create(new MarketingRecordingNarrationOptions { Enabled = true }), db,
            NullLogger<MarketingRecordingNarrationService>.Instance);
        var input = new MarketingRecordingNarrationRequest(Guid.NewGuid(), "A private narration script", false);

        var refused = await Assert.ThrowsAsync<MarketingRecordingAdviceException>(() => service.GenerateAsync(
            fixture.Company, fixture.Agent, fixture.User, input, default));
        Assert.Equal(MarketingRecordingAdviceException.NarrationReviewRequired, refused.Code);
        Assert.Null(speech.Request);

        var wav = await service.GenerateAsync(fixture.Company, fixture.Agent, fixture.User,
            input with { ReviewedAndAcceptsProviderUse = true, Language = "sv" }, default);

        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(fixture.User, speech.Request!.UserId);
        Assert.Equal("sv", speech.Request.Language);
        Assert.Equal("approved_marketing_recording_narration", speech.Request.Purpose);
        var receipts = await db.AuditEvents.IgnoreQueryFilters().ToArrayAsync();
        Assert.Equal(2, receipts.Length);
        Assert.All(receipts, row =>
        {
            Assert.Equal(fixture.Company, row.CompanyId);
            Assert.Equal(input.RecordingId.ToString("N"), row.TargetId);
            Assert.DoesNotContain(input.Script, string.Join(" ", row.Metadata.Values));
            Assert.Null(row.RationaleSummary);
        });
        Assert.Equal("7", Assert.Single(receipts, row => row.Outcome == "completed").Metadata["inputTokens"]);
    }

    private static Agent Maya(Guid id, Guid companyId) => new(id, companyId, "marketing", "Maya", "Marketing Manager", "Marketing",
        null, AgentSeniority.Lead, AgentStatus.Active, AgentAutonomyLevel.Level2);

    private sealed class Fixture(string response) : IMarketingAgentAccessGuard, IAgentReasoningGateway
    {
        public Guid Company { get; } = Guid.NewGuid();
        public Guid Agent { get; } = Guid.NewGuid();
        public Guid User { get; } = Guid.NewGuid();
        public List<AgentReasoningRequest> Requests { get; } = [];
        public MarketingRecordingAdviceService Service => new(this, this, NullLogger<MarketingRecordingAdviceService>.Instance);

        public Task<MarketingAgentAccessContext> RequireActiveMarketingAgentAsync(Guid companyId, Guid agentId, CancellationToken ct)
        {
            Assert.Equal(Company, companyId);
            Assert.Equal(Agent, agentId);
            return Task.FromResult(new MarketingAgentAccessContext(companyId, agentId, "Maya", "Marketing Manager", "Marketing", "active", "recommend"));
        }

        public Task<AgentReasoningResult> ReasonAsync(AgentReasoningRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new AgentReasoningResult(Guid.NewGuid(), AgentAiRunStatuses.Completed, "1.0.0",
                "Draft for review", [], 1m, [], [], [], [], StructuredResult: JsonNode.Parse(response)!.AsObject()));
        }

        public Task<AgentReasoningResult?> GetRunAsync(Guid companyId, Guid agentId, Guid runId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Speech : IApprovedSpeechGateway
    {
        public ApprovedSpeechRequest? Request { get; private set; }
        public Task<ApprovedSpeechProfile> GetProfileAsync(CancellationToken ct) => Task.FromResult(new ApprovedSpeechProfile(true, "speech-model", "sample-voice", "1"));

        public Task<ApprovedSpeechResult> GenerateAsync(ApprovedSpeechRequest request, CancellationToken ct)
        {
            Request = request;
            return Task.FromResult(new ApprovedSpeechResult(new byte[48], request.Text, "speech-model", "receipt", 7, 9, "{}", true));
        }
    }
}
