using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Api.Tests;

public sealed partial class MarketingVideoProductionTests
{
    [Theory]
    [InlineData("cinetic-ai", "A 20-second 4K film.")]
    [InlineData("template", "Render at 3840x2160.")]
    [InlineData("cinetic-ai", "Create cinematic footage of the team.")]
    public async Task Unsupported_footage_requirements_are_rejected_before_a_paid_job(string workflow, string prompt)
    {
        factory.AllowAi = true;
        await Seed(); using var client = Client();
        var response = await client.PostAsJsonAsync($"api/marketing/content/{brief}/videos",
            new CreateMarketingVideoRequest(1, 20, "landscape", workflow, VideoPrompt: prompt));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("No paid render was started", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, factory.Production.SubmitCalls);
        await factory.ExecuteDbContextAsync(async db => Assert.Empty(await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().ToListAsync()));
    }

    [Fact]
    public async Task Reviewed_video_prompt_does_not_append_a_stale_key_message()
    {
        factory.AllowAi = true;
        var current = "Current creative direction. " + new string('a', 1800);
        await Seed(current, "Old creative direction. " + new string('b', 1900));
        using var client = Client();
        var job = await Create(client, new(1, 30, Workflow: "cinetic-ai", Narration: true,
            VoiceoverScript: "Speak these reviewed words.", VideoPrompt: current));
        await factory.ExecuteDbContextAsync(async db => {
            var row = await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().SingleAsync(x => x.Id == job.Id);
            using var json = System.Text.Json.JsonDocument.Parse(row.InputJson);
            var text = json.RootElement.GetProperty("briefInput").GetProperty("brief").GetString()!;
            Assert.Contains(current, text);
            Assert.DoesNotContain("Old creative direction", text);
            Assert.Contains("Speak these reviewed words.", text);
            Assert.True(text.Length < 4000);
        });
        Assert.Equal(0, factory.Production.SubmitCalls);
    }

    [Theory]
    [InlineData("openai", "coral")]
    [InlineData("elevenlabs", "accountVoice")]
    public async Task Selected_voice_is_validated_and_frozen_in_production_input(string provider, string voice)
    {
        factory.AllowAi = true;
        await Seed(); using var client = Client();
        var invalid = await client.PostAsJsonAsync($"api/marketing/content/{brief}/videos",
            new CreateMarketingVideoRequest(1, Workflow: "cinetic-ai", Narration: true, NarrationProvider: provider, VoiceoverScript: "Hello world.", VoiceId: "wrong"));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var response = await client.PostAsJsonAsync($"api/marketing/content/{brief}/videos",
            new CreateMarketingVideoRequest(1, Workflow: "cinetic-ai", Narration: true, NarrationProvider: provider, VoiceoverScript: "Hello world.", VoiceId: voice));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await factory.ExecuteDbContextAsync(async db =>
        {
            var row = await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().SingleAsync();
            using var json = System.Text.Json.JsonDocument.Parse(row.InputJson);
            Assert.Equal(voice, json.RootElement.GetProperty("briefInput").GetProperty("narrationSettings").GetProperty("voiceId").GetString());
        });
        Assert.Equal(0, factory.Production.SubmitCalls);
    }

    [Theory]
    [InlineData(12, 60)]
    [InlineData(20, 60)]
    [InlineData(12, 0)]
    public async Task Timing_rejection_happens_before_creating_a_paid_job(int seconds, int words)
    {
        factory.AllowAi = true;
        await Seed(); using var client = Client();
        var script = string.Join(" ", Enumerable.Repeat("word", words));
        var response = await client.PostAsJsonAsync($"api/marketing/content/{brief}/videos",
            new CreateMarketingVideoRequest(1, seconds, Workflow: "cinetic-ai", Narration: true, VoiceoverScript: script));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("script", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, factory.Production.SubmitCalls);
        await factory.ExecuteDbContextAsync(async db => Assert.Empty(await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().ToListAsync()));
    }

    [Theory]
    [InlineData("Video production failed. Inspect the retained job in the local studio before another paid attempt.")]
    [InlineData("Production failed. The local job record and film log contain details.")]
    public async Task Renderer_failure_details_reach_the_app_without_retrying(string legacySummary)
    {
        await Seed(); using var client = Client(); var job = await Create(client);
        factory.Production.Failed = true;
        await Work(job.Id);
        var failed = Assert.Single((await client.GetFromJsonAsync<MarketingVideoDto[]>($"api/marketing/content/{brief}/videos"))!);
        Assert.Equal("AI_NARRATION_TIMING_CONFLICT", failed.FailureCode);
        Assert.Contains("24.9 seconds", failed.FailureSummary);
        await factory.ExecuteDbContextAsync(async db =>
        {
            var row = await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().SingleAsync(x => x.Id == job.Id);
            row.Fail("AI_NARRATION_TIMING_CONFLICT", legacySummary);
            await db.SaveChangesAsync();
        });
        var recovered = Assert.Single((await client.GetFromJsonAsync<MarketingVideoDto[]>($"api/marketing/content/{brief}/videos"))!);
        Assert.Contains("24.9 seconds", recovered.FailureSummary);
        await Work(job.Id);
        Assert.Equal(1, factory.Production.SubmitCalls);
    }
}
