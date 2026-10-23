using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using VirtualCompany.Shared.Contracts.Marketing;
namespace VirtualCompany.Api.Tests;
public sealed partial class MarketingVideoProductionTests
{
    [Fact]
    public async Task Package_archive_hides_it_cancels_all_unfinished_renders_and_preserves_history()
    {
        await Seed(); using var c = Client(); var p = await Package(c);
        await Work(p.Formats[0].Video.Id); // A submitted render must still be cancelled by the worker.
        using var foreign = Client(other);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsJsonAsync($"api/marketing/video-packages/{p.Id}/archive", new { })).StatusCode);
        Assert.Single((await c.GetFromJsonAsync<MarketingVideoPackageDto[]>($"api/marketing/content/{brief}/video-packages"))!);
        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync($"api/marketing/video-packages/{p.Id}/archive", new { })).StatusCode);
        using var reloaded = Client();
        Assert.Empty((await reloaded.GetFromJsonAsync<MarketingVideoPackageDto[]>($"api/marketing/content/{brief}/video-packages"))!);
        var history = await Videos(reloaded);
        Assert.Equal(3, history.Length); Assert.All(history, x => Assert.Equal("cancelling", x.State));
        foreach (var f in p.Formats) { await Work(f.Video.Id); await Work(f.Video.Id); }
        Assert.All(await Videos(reloaded), x => Assert.Equal("cancelled", x.State));
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync($"api/marketing/content/{brief}/video-packages", new CreateMarketingVideoPackageRequest(1, 6))).StatusCode);
    }

    [Fact]
    public async Task Package_archive_preserves_finished_renders_and_export_history()
    {
        await Seed(); using var c = Client(); var p = await PackageReady(c);
        await ApprovePackageVersion(c, p.Formats[0].Video);
        var export = await Export(c, p, p.Formats[0].Video);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync($"api/marketing/video-packages/{p.Id}/archive", new { })).StatusCode);
        Assert.All(await Videos(c), x => Assert.Equal("ready", x.State));
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync($"api/marketing/video-package-exports/{export.Id}/content")).StatusCode);
    }
    private async Task<MarketingVideoPackageDto> Package(HttpClient c, int version = 1)
    {
        var response = await c.PostAsJsonAsync($"api/marketing/content/{brief}/video-packages", new CreateMarketingVideoPackageRequest(version, 6));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<MarketingVideoPackageDto>())!;
    }
    private async Task<MarketingVideoPackageDto> PackageReady(HttpClient c)
    {
        var p = await Package(c); factory.Production.Completed = true;
        foreach (var f in p.Formats) await Work(f.Video.Id);
        return Assert.Single((await c.GetFromJsonAsync<MarketingVideoPackageDto[]>($"api/marketing/content/{brief}/video-packages"))!);
    }
    private async Task ApprovePackageVersion(HttpClient c, MarketingVideoDto video)
    {
        var review = await Review(c, video);
        var result = await c.PostAsJsonAsync($"api/marketing/videos/{video.Id}/approve", new ApproveMarketingVideoRequest(review.ApprovalId, review.Token, Guid.NewGuid(), true));
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync());
    }
    private static ExportMarketingVideoPackageRequest Selection(params MarketingVideoDto[] videos) => new(videos.Select(x => new MarketingVideoExportSelection(x.Id, x.OutputSha256)).ToArray());
    private async Task<MarketingVideoPackageExportDto> Export(HttpClient c, MarketingVideoPackageDto p, params MarketingVideoDto[] rows)
    {
        var result = await c.PostAsJsonAsync($"api/marketing/video-packages/{p.Id}/exports", Selection(rows));
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync());
        return (await result.Content.ReadFromJsonAsync<MarketingVideoPackageExportDto>())!;
    }
    [Fact]
    public async Task Package_is_idempotent_and_creates_three_local_format_families()
    {
        await Seed(); using var c = Client(); var p = await Package(c); var replay = await Package(c);
        Assert.Equal(p.Id, replay.Id); Assert.Equal(3, (await Videos(c)).Length);
        Assert.Equal(new[] { "portrait", "square", "landscape" }, p.Formats.Select(x => x.Format));
        Assert.All(p.Formats, x => { Assert.Equal("template", x.Video.Workflow); Assert.False(x.Video.Narration); });
        Assert.Equal(3, p.Formats.Select(x => x.Video.FamilyId).Distinct().Count());
        using var foreign = Client(other);
        Assert.Empty((await foreign.GetFromJsonAsync<MarketingVideoPackageDto[]>($"api/marketing/content/{brief}/video-packages"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsJsonAsync($"api/marketing/content/{brief}/video-packages", new CreateMarketingVideoPackageRequest(1))).StatusCode);
    }
    [Fact]
    public async Task Zip_contains_only_explicitly_selected_approved_versions_and_retains_provenance()
    {
        await Seed(); using var c = Client(); var p = await PackageReady(c); var portrait = p.Formats[0].Video;
        await ApprovePackageVersion(c, portrait); var export = await Export(c, p, portrait);
        var bytes = await c.GetByteArrayAsync($"api/marketing/video-package-exports/{export.Id}/content");
        Assert.Equal(export.Sha256, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        using var zip = new ZipArchive(new MemoryStream(bytes));
        Assert.Equal(new[] { "brief.json", "manifest.json", "portrait/thumbnail-v1.jpg", "portrait/video-v1.mp4", "post-text.txt" }, zip.Entries.Select(x => x.FullName).Order());
        using var manifest = JsonDocument.Parse(export.ManifestJson);
        Assert.False(manifest.RootElement.GetProperty("shipReady").GetBoolean());
        var record = Assert.Single(manifest.RootElement.GetProperty("versions").EnumerateArray());
        Assert.Equal(portrait.Id, record.GetProperty("videoId").GetGuid()); Assert.Equal(portrait.OutputSha256, record.GetProperty("sha256").GetString());
        Assert.NotEqual(Guid.Empty, record.GetProperty("approvalId").GetGuid());
        using var foreign = Client(other);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.GetAsync($"api/marketing/video-package-exports/{export.Id}/content")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsJsonAsync($"api/marketing/video-packages/{p.Id}/exports", Selection(portrait))).StatusCode);
        var reloaded = Assert.Single((await c.GetFromJsonAsync<MarketingVideoPackageDto[]>($"api/marketing/content/{brief}/video-packages"))!);
        Assert.Equal(export.Id, Assert.Single(reloaded.Exports).Id);
    }
    [Fact]
    public async Task Unapproved_wrong_checksum_and_duplicate_selections_cannot_be_exported()
    {
        await Seed(); using var c = Client(); var p = await PackageReady(c); var row = p.Formats[0].Video;
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync($"api/marketing/video-packages/{p.Id}/exports", Selection(row))).StatusCode);
        await ApprovePackageVersion(c, row);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync($"api/marketing/video-packages/{p.Id}/exports", Selection(row with { OutputSha256 = new string('0', 64) }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"api/marketing/video-packages/{p.Id}/exports", Selection(row, row))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"api/marketing/video-packages/{p.Id}/exports", Selection())).StatusCode);
    }
    [Fact]
    public async Task Revision_invalidates_old_export_download_but_keeps_export_history()
    {
        await Seed(); using var c = Client(); var p = await PackageReady(c); var row = p.Formats[0].Video;
        await ApprovePackageVersion(c, row); var export = await Export(c, p, row);
        row = (await Videos(c)).Single(x => x.Id == row.Id); var revision = await Revise(c, row);
        Assert.Equal(HttpStatusCode.Conflict, (await c.GetAsync($"api/marketing/video-package-exports/{export.Id}/content")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync($"api/marketing/video-packages/{p.Id}/exports", Selection(row))).StatusCode);
        var latest = Assert.Single((await c.GetFromJsonAsync<MarketingVideoPackageDto[]>($"api/marketing/content/{brief}/video-packages"))!);
        Assert.Equal(revision.Id, latest.Formats[0].Video.Id); Assert.Single(latest.Exports); Assert.False(latest.Formats[0].Video.IsApproved);
    }
    [Fact]
    public async Task Tampered_thumbnail_or_stored_zip_never_downloads_as_an_approved_export()
    {
        await Seed(); using var c = Client(); var p = await PackageReady(c); var row = p.Formats[0].Video;
        await ApprovePackageVersion(c, row); factory.Production.ThumbnailUnavailable = true;
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync($"api/marketing/video-packages/{p.Id}/exports", Selection(row))).StatusCode);
        factory.Production.ThumbnailUnavailable = false; factory.Production.BadThumbnail = true;
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync($"api/marketing/video-packages/{p.Id}/exports", Selection(row))).StatusCode);
        factory.Production.BadThumbnail = false; var export = await Export(c, p, row);
        string key = "";
        await factory.ExecuteDbContextAsync(async db => { key = (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(db.Set<VirtualCompany.Domain.Entities.MarketingVideoPackageExport>()).Where(x => x.CompanyId == company && x.Id == export.Id))).StorageKey; });
        factory.DocumentStorage.StoredObjects[key][0] ^= 1;
        Assert.Equal(HttpStatusCode.Conflict, (await c.GetAsync($"api/marketing/video-package-exports/{export.Id}/content")).StatusCode);
    }
}
