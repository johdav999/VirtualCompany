using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Api.Tests;

public sealed partial class MarketingVideoProductionTests
{
    private static UpdateMarketingContentBriefRequest EditedBrief(int version = 1) =>
        new(version, "Updated campaign", "New creative direction", "Business owners", "facebook", "English",
            "Learn more", "Increase engagement", "awareness", "Our message", "Our offer");

    [Fact]
    public async Task Editing_a_brief_after_video_creation_persists_revision_without_rewriting_video()
    {
        await Seed(); using var client = Client();
        var video = await Create(client);
        var response = await client.PutAsJsonAsync($"api/marketing/content/{brief}", EditedBrief());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var edited = await response.Content.ReadFromJsonAsync<MarketingContentBriefDto>();
        Assert.Equal(2, edited!.Version);
        Assert.Equal("draft", edited.Status);
        var reloaded = await client.GetFromJsonAsync<MarketingContentBriefDto[]>("api/marketing/content");
        Assert.Equal("facebook", reloaded!.Single().Channel);
        Assert.Equal("Business owners", reloaded.Single().Audience);
        Assert.Equal("English", reloaded.Single().Language);
        var videos = await client.GetFromJsonAsync<MarketingVideoDto[]>($"api/marketing/content/{brief}/videos");
        Assert.Equal(video.Id, videos!.Single().Id);
        Assert.Equal(1, videos.Single().BriefVersion);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"api/marketing/content/{brief}", EditedBrief())).StatusCode);
        var afterConflict = await client.GetFromJsonAsync<MarketingContentBriefDto[]>("api/marketing/content");
        Assert.Equal(2, afterConflict!.Single().Version);
    }

    [Fact]
    public async Task Editing_rejects_other_tenant_and_invalid_fields_without_mutation()
    {
        await Seed(); using var client = Client(); using var otherClient = Client(other);
        Assert.Equal(HttpStatusCode.NotFound, (await otherClient.PutAsJsonAsync($"api/marketing/content/{brief}", EditedBrief())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"api/marketing/content/{brief}", EditedBrief() with { Purpose = new string('x', 2001) })).StatusCode);
        var briefs = await client.GetFromJsonAsync<MarketingContentBriefDto[]>("api/marketing/content");
        Assert.Equal(1, briefs!.Single().Version);
    }

    [Fact]
    public async Task Editing_an_approved_brief_requires_review_again_and_records_audit()
    {
        await Seed();
        await factory.SeedAsync(async db =>
        {
            var entity = await db.MarketingContentBriefs.IgnoreQueryFilters().SingleAsync(x => x.Id == brief);
            entity.Submit(); entity.Review(true);
        });
        using var client = Client();
        var response = await client.PutAsJsonAsync($"api/marketing/content/{brief}", EditedBrief(3));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var edited = await response.Content.ReadFromJsonAsync<MarketingContentBriefDto>();
        Assert.Equal("draft", edited!.Status);
        Assert.Equal(4, edited.Version);
        await factory.SeedAsync(async db =>
        {
            Assert.True(await db.AuditEvents.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == company && x.Action == "marketing.content.brief_edited"));
        });
    }
}
