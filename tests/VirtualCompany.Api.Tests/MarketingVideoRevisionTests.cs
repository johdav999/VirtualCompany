using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Api.Tests;

public sealed partial class MarketingVideoProductionTests
{
    private async Task<MarketingVideoDto> Ready(HttpClient c)
    {
        var row = await Create(c); factory.Production.Completed = true; await Work(row.Id);
        return (await Videos(c)).Single(x => x.Id == row.Id);
    }
    private async Task<MarketingVideoDto[]> Videos(HttpClient c) => (await c.GetFromJsonAsync<MarketingVideoDto[]>($"api/marketing/content/{brief}/videos"))!;
    private async Task<MarketingVideoApprovalReview> Review(HttpClient c, MarketingVideoDto row)
    {
        var response = await c.PostAsJsonAsync($"api/marketing/videos/{row.Id}/approval-review", new ReviewMarketingVideoRequest(row.ReviewVersion, row.OutputSha256));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<MarketingVideoApprovalReview>())!;
    }
    private static ReviseMarketingVideoRequest Revision(MarketingVideoDto row, string headline = "Write now") =>
        new(row.ReviewVersion, row.OutputSha256, "Shorten the headline", headline);
    private async Task<MarketingVideoDto> Revise(HttpClient c, MarketingVideoDto row)
    {
        var response = await c.PostAsJsonAsync($"api/marketing/videos/{row.Id}/revisions", Revision(row));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<MarketingVideoDto>())!;
    }
    [Fact]
    public async Task Revision_keeps_the_previous_video_and_records_a_new_asset_version_without_duplicate_jobs()
    {
        await Seed(); using var c = Client(); var first = await Ready(c);
        var bytes = await c.GetByteArrayAsync($"api/marketing/videos/{first.Id}/content");
        var next = await Revise(c, first); var replay = await Revise(c, first);
        Assert.Equal(next.Id, replay.Id); Assert.Equal(first.FamilyId, next.FamilyId);
        Assert.Equal(first.Id, next.ParentProductionId); Assert.Equal(2, next.VersionNumber); Assert.False(next.IsApproved);
        await Work(next.Id);
        var versions = await Videos(c);
        Assert.Equal(2, versions.Length); Assert.Equal("superseded", versions.Single(x => x.Id == first.Id).ApprovalState);
        Assert.Equal(bytes, await c.GetByteArrayAsync($"api/marketing/videos/{first.Id}/content"));
        await factory.ExecuteDbContextAsync(async db =>
        {
            var assets = await db.MarketingCreativeAssets.IgnoreQueryFilters().Where(x => x.CompanyId == company).OrderBy(x => x.VersionNumber).ToArrayAsync();
            Assert.Equal(2, assets.Length); Assert.All(assets, x => Assert.Equal(first.FamilyId, x.AssetFamilyId));
            Assert.Equal(new[] { 1, 2 }, assets.Select(x => x.VersionNumber));
            var source = await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().SingleAsync(x => x.Id == first.Id);
            var revised = await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().SingleAsync(x => x.Id == next.Id);
            Assert.NotEqual(source.InputHash, revised.InputHash); Assert.Contains("Write now", revised.InputJson);
        });
    }
    [Fact]
    public async Task Shared_approval_is_bound_to_exact_version_and_survives_reload_but_not_a_revision()
    {
        await Seed(); using var c = Client(); var first = await Ready(c);
        var review = await Review(c, first); Assert.True(review.CanApprove);
        var command = new ApproveMarketingVideoRequest(review.ApprovalId, review.Token, Guid.NewGuid(), true);
        var response = await c.PostAsJsonAsync($"api/marketing/videos/{first.Id}/approve", command);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        using var reload = Client(); var approved = Assert.Single(await Videos(reload));
        Assert.True(approved.IsApproved); Assert.Equal("approved", approved.ApprovalState); Assert.NotNull(approved.ApprovedUtc);
        var replay = await c.PostAsJsonAsync($"api/marketing/videos/{first.Id}/approve", command);
        Assert.True(replay.IsSuccessStatusCode);
        var next = await Revise(c, approved);
        Assert.False(next.IsApproved);
        var old = (await Videos(c)).Single(x => x.Id == first.Id);
        Assert.False(old.IsApproved); Assert.Equal("superseded", old.ApprovalState); Assert.NotNull(old.ApprovedUtc);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync($"api/marketing/videos/{first.Id}/approve", command with { ClientRequestId = Guid.NewGuid() })).StatusCode);
    }
    [Theory]
    [InlineData("input")]
    [InlineData("qa")]
    [InlineData("brief")]
    [InlineData("media")]
    public async Task Changed_review_material_blocks_a_stale_approval(string changed)
    {
        await Seed(); using var c = Client(); var first = await Ready(c); var review = await Review(c, first);
        await Mutate(first.Id, changed);
        var result = await c.PostAsJsonAsync($"api/marketing/videos/{first.Id}/approve", new ApproveMarketingVideoRequest(review.ApprovalId, review.Token, Guid.NewGuid(), true));
        Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
        Assert.False(Assert.Single(await Videos(c)).IsApproved);
    }
    [Fact]
    public async Task An_already_approved_video_becomes_effectively_stale_if_stored_bytes_change()
    {
        await Seed(); using var c = Client(); var first = await Ready(c); var review = await Review(c, first);
        var result = await c.PostAsJsonAsync($"api/marketing/videos/{first.Id}/approve", new ApproveMarketingVideoRequest(review.ApprovalId, review.Token, Guid.NewGuid(), true));
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync());
        await Mutate(first.Id, "media");
        var current = Assert.Single(await Videos(c));
        Assert.False(current.IsApproved); Assert.Equal("stale", current.ApprovalState); Assert.NotNull(current.ApprovedUtc);
    }
    private async Task Mutate(Guid id, string kind)
    {
        if (kind == "media") { factory.DocumentStorage.StoredObjects.Values.Single()[15] ^= 1; return; }
        await factory.ExecuteDbContextAsync(async db =>
        {
            if (kind == "brief") (await db.MarketingContentBriefs.IgnoreQueryFilters().SingleAsync(x => x.Id == brief)).RequestRevision();
            else
            {
                var row = await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().SingleAsync(x => x.Id == id);
                db.Entry(row).Property(kind == "input" ? "InputJson" : "QaJson").CurrentValue = "{\"changed\":true}";
            }
            await db.SaveChangesAsync();
        });
    }
    [Fact]
    public async Task Tenant_isolation_and_confirmation_are_enforced_on_all_review_commands()
    {
        await Seed(); using var c = Client(); var first = await Ready(c); var review = await Review(c, first);
        using var foreign = Client(other);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsJsonAsync($"api/marketing/videos/{first.Id}/revisions", Revision(first))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsJsonAsync($"api/marketing/videos/{first.Id}/approval-review", new ReviewMarketingVideoRequest(first.ReviewVersion, first.OutputSha256))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsJsonAsync($"api/marketing/videos/{first.Id}/approve", new ApproveMarketingVideoRequest(review.ApprovalId, review.Token, Guid.NewGuid(), true))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"api/marketing/videos/{first.Id}/approve", new ApproveMarketingVideoRequest(review.ApprovalId, review.Token, Guid.NewGuid(), false))).StatusCode);
    }
    [Fact]
    public async Task Template_feedback_without_an_explicit_change_is_rejected_and_different_duplicate_revisions_conflict()
    {
        await Seed(); using var c = Client(); var first = await Ready(c);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"api/marketing/videos/{first.Id}/revisions", new ReviseMarketingVideoRequest(first.ReviewVersion, first.OutputSha256, "Make it nicer"))).StatusCode);
        await Revise(c, first);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync($"api/marketing/videos/{first.Id}/revisions", Revision(first, "Other headline"))).StatusCode);
    }
}
