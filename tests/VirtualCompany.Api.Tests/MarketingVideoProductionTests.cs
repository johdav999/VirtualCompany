using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Sales;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Api.Tests;

public sealed partial class MarketingVideoProductionTests : IDisposable
{
    private readonly VideoFactory factory = new();
    private readonly Guid company = Guid.NewGuid(), other = Guid.NewGuid(), brief = Guid.NewGuid();
    public void Dispose() => factory.Dispose();
    private sealed class VideoFactory : TestWebApplicationFactory
    {
        public FakeProduction Production { get; } = new();
        public FakeVideoPublisher Publisher { get; } = new();
        public IMarketingAssetSafetyScanner? Scanner { get; set; }
        public bool AllowAi { get; set; }
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                services.Configure<MarketingVideoOptions>(o => { o.Enabled = true; o.AllowAiProduction = AllowAi; });
                services.RemoveAll<IVideoProductionClient>();
                services.AddSingleton<IVideoProductionClient>(Production);
                services.RemoveAll<IMarketingChannelPublisher>();
                services.AddSingleton<IMarketingChannelPublisher>(Publisher);
                if (Scanner is not null)
                {
                    services.RemoveAll<IMarketingAssetSafetyScanner>();
                    services.AddSingleton<IMarketingAssetSafetyScanner>(Scanner);
                }
            });
        }
    }
    private sealed class FakeProduction : IVideoProductionClient
    {
        public Task<IReadOnlyList<MarketingNarrationVoice>> VoicesAsync(string provider, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<MarketingNarrationVoice>>([new(provider == "openai" ? "coral" : "accountVoice", "Test voice")]);
        public byte[] Content { get; set; } = [0, 0, 0, 16, 102, 116, 121, 112, 105, 115, 111, 109, 0, 0, 0, 0];
        public Dictionary<string, Guid> Jobs { get; } = [];
        public bool LoseFirstResponse, CorruptHash, Completed, Cancelled;
        public bool Failed;
        public int SubmitCalls; public bool BadThumbnail, ThumbnailUnavailable;
        private VideoProductionStatus Status(Guid id) => new(id, Failed ? "failed" : Cancelled ? "cancelled" : Completed ? "succeeded" : "queued", Completed ? 100 : 0, Failed ? "AI_NARRATION_TIMING_CONFLICT" : null,
            CorruptHash ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(Content)).ToLowerInvariant(), true,
            "{\"technicalQaPassed\":true,\"creativeQaPassed\":false,\"shipReady\":false}", Failed ? "Voice-over takes 24.9 seconds and cannot fit the 12-second video." : null);
        public Task<VideoProductionStatus> SubmitAsync(string input, string key, CancellationToken ct)
        {
            SubmitCalls++;
            if (!Jobs.TryGetValue(key, out var id)) Jobs[key] = id = Guid.NewGuid();
            if (LoseFirstResponse && SubmitCalls == 1) throw new HttpRequestException("Fixture: accepted but response lost");
            return Task.FromResult(Status(id));
        }
        public Task<VideoProductionStatus> GetAsync(Guid id, CancellationToken ct) => Task.FromResult(Status(id));
        public Task CancelAsync(Guid id, CancellationToken ct) { Cancelled = true; return Task.CompletedTask; }
        public Task<byte[]> DownloadAsync(Guid id, CancellationToken ct) => Task.FromResult(Content);
        public Task<VideoProductionThumbnail> DownloadThumbnailAsync(Guid id, CancellationToken ct) => ThumbnailUnavailable ? throw new HttpRequestException("Fixture: renderer unavailable") : Task.FromResult(new VideoProductionThumbnail([255, 216, 255, 217], BadThumbnail ? new string('0',64) : Convert.ToHexString(SHA256.HashData(Content)).ToLowerInvariant()));
    }
    private async Task Seed(string purpose = "Write your next story", string keyMessage = "Not specified")
    {
        await factory.SeedAsync(db =>
        {
            var user = new User(Guid.NewGuid(), "video-owner@example.com", "Video Owner", "dev-header", "video-owner");
            db.Users.Add(user);
            db.Companies.AddRange(new Company(company, "Prosa"), new Company(other, "Other"));
            foreach (var c in new[] { company, other })
            {
                var membership = new CompanyMembership(Guid.NewGuid(), c, user.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active);
                db.CompanyMemberships.Add(membership);
                db.CompanyResponsibilityAssignments.Add(new CompanyResponsibilityAssignment(Guid.NewGuid(), c, ResponsibilityArea.Marketing,
                    ResponsibilityAssignmentKind.Primary, membership.Id, null, AgentAutonomyLevel.Level1, null, null));
            }
            db.MarketingContentBriefs.Add(new(brief, company, "Discover Prosa", purpose, "Swedish authors", "social", "sv", "Clear", "Discover Prosa", null, null, null, user.Id, null, keyMessage: keyMessage));
            return Task.CompletedTask;
        });
    }
    private HttpClient Client(Guid? scope = null)
    {
        var c = factory.CreateClient();
        c.DefaultRequestHeaders.Add("X-Company-Id", (scope ?? company).ToString());
        c.DefaultRequestHeaders.Add("X-Dev-Auth-Subject", "video-owner");
        c.DefaultRequestHeaders.Add("X-Dev-Auth-Email", "video-owner@example.com");
        return c;
    }
    private async Task<MarketingVideoDto> Create(HttpClient c, CreateMarketingVideoRequest? request = null)
    {
        var response = await c.PostAsJsonAsync($"api/marketing/content/{brief}/videos", request ?? new(1));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<MarketingVideoDto>())!;
    }
    private Task Work(Guid id, Guid? scope = null) => factory.ExecuteScopeAsync(s =>
        s.ServiceProvider.GetRequiredService<MarketingVideoWorker>().ProcessAsync(scope ?? company, id, CancellationToken.None));

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    public async Task Repeated_long_purpose_is_sent_once_without_losing_direction(string prefix)
    {
        var purpose = new string('a', 1983);
        await Seed(purpose, prefix + purpose);
        using var client = Client();
        var video = await Create(client);
        await factory.ExecuteDbContextAsync(async db =>
        {
            var row = await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().SingleAsync(x => x.Id == video.Id);
            using var input = System.Text.Json.JsonDocument.Parse(row.InputJson);
            var direction = input.RootElement.GetProperty("briefInput").GetProperty("brief").GetString()!;
            Assert.Contains(prefix + purpose, direction);
            Assert.True(direction.Length < 4000);
            Assert.Equal(direction.IndexOf(purpose, StringComparison.Ordinal), direction.LastIndexOf(purpose, StringComparison.Ordinal));
            Assert.Contains("Required claims:", direction);
            Assert.Contains("internal draft requiring human review", direction);
        });
    }

    [Fact]
    public async Task Distinct_long_fields_are_not_silently_truncated()
    {
        await Seed(new string('a', 1983), new string('b', 1983));
        using var client = Client();
        var response = await client.PostAsJsonAsync($"api/marketing/content/{brief}/videos", new CreateMarketingVideoRequest(1));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadAsStringAsync();
        Assert.Contains("combined video production brief", error);
        Assert.Contains("Purpose", error);
        await factory.ExecuteDbContextAsync(async db => Assert.Empty(await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().ToListAsync()));
    }

    [Fact]
    public async Task Explicit_captions_replace_extractive_template_copy()
    {
        await Seed("Visual direction: show a camera moving. Voice-over: do not display this.");
        using var client = Client();
        var video = await Create(client, new(1, Headline: "Our company", OnScreenMessage: "Your connected workforce", OnScreenCallToAction: "Explore"));
        await factory.ExecuteDbContextAsync(async db =>
        {
            var row = await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().SingleAsync(x => x.Id == video.Id);
            using var input = System.Text.Json.JsonDocument.Parse(row.InputJson);
            var edits = input.RootElement.GetProperty("templateEdits");
            Assert.Equal("Your connected workforce", edits.GetProperty("message").GetString());
            Assert.Equal("Explore", edits.GetProperty("callToAction").GetString());
        });
    }

    [Fact]
    public async Task Music_voice_provider_and_authoritative_script_are_frozen_in_request()
    {
        factory.AllowAi = true;
        await Seed("Visual direction: city.\nVoice-over: obsolete words");
        using var client = Client();
        var video = await Create(client, new(1, Workflow: "cinetic-ai", Narration: true, MusicProvider: "elevenlabs", NarrationProvider: "elevenlabs", VoiceoverScript: "Speak these exact words."));
        await factory.ExecuteDbContextAsync(async db =>
        {
            var row = await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().SingleAsync(x => x.Id == video.Id);
            using var input = System.Text.Json.JsonDocument.Parse(row.InputJson);
            var value = input.RootElement.GetProperty("briefInput");
            Assert.Equal("elevenlabs", value.GetProperty("musicProvider").GetString());
            Assert.Equal("elevenlabs", value.GetProperty("narrationProvider").GetString());
            Assert.Contains("| Speak these exact words. |", value.GetProperty("brief").GetString());
            Assert.DoesNotContain("\nVoice-over: obsolete words", value.GetProperty("brief").GetString());
        });
    }

    [Fact]
    public async Task Template_cannot_request_paid_music()
    {
        await Seed(); using var client = Client();
        var response = await client.PostAsJsonAsync($"api/marketing/content/{brief}/videos", new CreateMarketingVideoRequest(1, MusicProvider: "elevenlabs"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Duplicate_submission_reload_and_completed_import_keep_one_draft_with_verified_bytes()
    {
        await Seed(); using var c = Client();
        var first = await Create(c); var replay = await Create(c);
        Assert.Equal(first.Id, replay.Id);
        await Work(first.Id);
        // A new API request/scope sees persisted state, independently of the original page.
        using var reloaded = Client();
        Assert.Single((await reloaded.GetFromJsonAsync<MarketingVideoDto[]>($"api/marketing/content/{brief}/videos"))!);
        factory.Production.Completed = true;
        await Work(first.Id); await Work(first.Id);
        var ready = Assert.Single((await reloaded.GetFromJsonAsync<MarketingVideoDto[]>($"api/marketing/content/{brief}/videos"))!);
        Assert.Equal("ready", ready.State); Assert.Equal(100, ready.Progress); Assert.NotNull(ready.AssetId);
        Assert.Equal(factory.Production.Content, await reloaded.GetByteArrayAsync($"api/marketing/videos/{first.Id}/content"));
        await factory.ExecuteDbContextAsync(async db =>
        {
            var asset = Assert.Single(await db.MarketingCreativeAssets.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync());
            Assert.Equal("draft", asset.Status); Assert.Equal("video/mp4", asset.MediaType);
            Assert.Contains("\"shipReady\":false", asset.ProvenanceJson);
            Assert.Equal("pending", Assert.Single(await db.MarketingCreativeAssetScans.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync()).Result);
        });
        Assert.Single(factory.Production.Jobs);
    }
    [Fact]
    public async Task Other_company_cannot_list_read_cancel_or_submit_to_the_source_brief()
    {
        await Seed(); using var c = Client(); var job = await Create(c);
        using var foreign = Client(other);
        Assert.Empty((await foreign.GetFromJsonAsync<MarketingVideoDto[]>($"api/marketing/content/{brief}/videos"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.GetAsync($"api/marketing/videos/{job.Id}/content")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsJsonAsync($"api/marketing/videos/{job.Id}/cancel", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsJsonAsync($"api/marketing/content/{brief}/videos", new CreateMarketingVideoRequest(1))).StatusCode);
        await Work(job.Id, other);
        Assert.Empty(factory.Production.Jobs);
    }
    [Fact]
    public async Task Lost_submit_response_reuses_the_durable_idempotency_key()
    {
        await Seed(); using var c = Client(); var job = await Create(c);
        factory.Production.LoseFirstResponse = true;
        await Work(job.Id); await Work(job.Id);
        Assert.Equal(2, factory.Production.SubmitCalls); Assert.Single(factory.Production.Jobs);
        var row = Assert.Single((await c.GetFromJsonAsync<MarketingVideoDto[]>($"api/marketing/content/{brief}/videos"))!);
        Assert.Equal("queued", row.State); Assert.Null(row.FailureCode);
    }
    [Fact]
    public async Task Cancel_after_a_lost_submission_response_reconciles_the_existing_external_job()
    {
        await Seed(); using var c = Client(); var job = await Create(c);
        factory.Production.LoseFirstResponse = true;
        await Work(job.Id);
        await c.PostAsJsonAsync($"api/marketing/videos/{job.Id}/cancel", new { });
        await Work(job.Id); await Work(job.Id);
        Assert.Single(factory.Production.Jobs); Assert.True(factory.Production.Cancelled);
        Assert.Equal("cancelled", Assert.Single((await c.GetFromJsonAsync<MarketingVideoDto[]>($"api/marketing/content/{brief}/videos"))!).State);
    }
    [Fact]
    public async Task Cancel_before_submission_never_starts_a_render()
    {
        await Seed(); using var c = Client(); var job = await Create(c);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync($"api/marketing/videos/{job.Id}/cancel", new { })).StatusCode);
        await Work(job.Id);
        Assert.Empty(factory.Production.Jobs);
        Assert.Equal("cancelled", Assert.Single((await c.GetFromJsonAsync<MarketingVideoDto[]>($"api/marketing/content/{brief}/videos"))!).State);
    }
    [Fact]
    public async Task Cancel_active_job_waits_for_service_and_never_imports_output()
    {
        await Seed(); using var c = Client(); var job = await Create(c); await Work(job.Id);
        await c.PostAsJsonAsync($"api/marketing/videos/{job.Id}/cancel", new { });
        await Work(job.Id); await Work(job.Id);
        Assert.True(factory.Production.Cancelled);
        Assert.Equal("cancelled", Assert.Single((await c.GetFromJsonAsync<MarketingVideoDto[]>($"api/marketing/content/{brief}/videos"))!).State);
        Assert.Empty(factory.DocumentStorage.StoredObjects);
    }
    [Fact]
    public async Task Corrupt_output_fails_without_creating_an_asset()
    {
        await Seed(); using var c = Client(); var job = await Create(c);
        factory.Production.Completed = true; factory.Production.CorruptHash = true;
        await Work(job.Id);
        var row = Assert.Single((await c.GetFromJsonAsync<MarketingVideoDto[]>($"api/marketing/content/{brief}/videos"))!);
        Assert.Equal("failed", row.State); Assert.Equal("checksum_mismatch", row.FailureCode);
        Assert.Empty(factory.DocumentStorage.StoredObjects);
    }
    [Theory]
    [InlineData(0, 12, "template", false, 409)]
    [InlineData(1, 31, "template", false, 400)]
    [InlineData(1, 12, "template", true, 400)]
    [InlineData(1, 12, "cinetic-ai", true, 409)]
    public async Task Stale_invalid_and_unapproved_paid_requests_do_not_enqueue(int version, int duration, string mode, bool narration, int expected)
    {
        await Seed(); using var c = Client();
        var response = await c.PostAsJsonAsync($"api/marketing/content/{brief}/videos", new CreateMarketingVideoRequest(version, duration, "portrait", mode, narration));
        Assert.Equal(expected, (int)response.StatusCode); Assert.Empty(factory.Production.Jobs);
    }
}
