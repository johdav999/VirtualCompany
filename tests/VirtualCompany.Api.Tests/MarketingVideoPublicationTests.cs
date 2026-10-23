using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Sales;
using VirtualCompany.Shared.Contracts.Marketing;
namespace VirtualCompany.Api.Tests;
public sealed partial class MarketingVideoProductionTests
{
    private sealed class FakeVideoPublisher : IMarketingChannelPublisher, IMarketingVideoChannelPublisher
    {
        public string Provider => "meta";
        public int Calls; public byte[]? Uploaded;
        public string Outcome = "succeeded", Verification = "ambiguous", Reason = "fixture";
        public bool Reauthorization; public Exception? UploadError;
        public Task<MarketingChannelDispatchResult> PublishAsync(string d, string a, string p, string s, CancellationToken ct) => throw new InvalidOperationException("Video must use binary upload.");
        public Task<MarketingChannelDispatchResult> PublishVideoAsync(string d, string c, byte[] b, string s, CancellationToken ct)
        { Calls++; Uploaded = b; if (UploadError is not null) throw UploadError; return Task.FromResult(new MarketingChannelDispatchResult(Outcome, Outcome == "succeeded" ? "123456789" : null, Outcome == "retryable" ? "rate_limited" : Reason, "Fixture provider only", Reauthorization)); }
        public Task<MarketingChannelDispatchResult> ReconcileVideoAsync(string r, string s, CancellationToken ct) => Task.FromResult(new MarketingChannelDispatchResult(Verification, r, Reason, "Fixture verification only", Reauthorization));
        public Task<MarketingChannelDispatchResult> ReconcileAsync(string d, string r, string s, CancellationToken ct) => ReconcileVideoAsync(r, s, ct);
    }
    private Guid connection;
    private const string VideoCapabilities = "{\"actions\":[\"publish_facebook_video\"]}";
    private sealed class CapturingVideoScanner : IMarketingAssetSafetyScanner
    {
        public MarketingAssetScanRequest? Request;
        public Task<MarketingAssetScanResult> ScanAsync(MarketingAssetScanRequest request, CancellationToken ct)
        {
            Request = request;
            return Task.FromResult(new MarketingAssetScanResult("fixture", "large-video-scan", "test-v1", "passed", "fixture", "{}", DateTime.UtcNow));
        }
    }
    [Fact]
    public async Task Video_larger_than_image_limit_can_be_scanned_approved_and_published_without_changing_bytes()
    {
        var scanner = new CapturingVideoScanner(); factory.Scanner = scanner;
        var header = factory.Production.Content;
        factory.Production.Content = new byte[25 * 1024 * 1024 + 1];
        header.CopyTo(factory.Production.Content, 0);
        await Seed(); using var c = Client();
        var video = await PublicationVideo(c, scan: false);
        var scan = await c.PostAsJsonAsync($"api/marketing/creative-assets/{video.AssetId}/rescan", new { });
        Assert.True(scan.IsSuccessStatusCode, await scan.Content.ReadAsStringAsync());
        Assert.NotNull(scanner.Request);
        Assert.Equal(company, scanner.Request.CompanyId);
        Assert.EndsWith(".mp4", scanner.Request.FileName);
        Assert.Equal("video/mp4", scanner.Request.ContentType);
        Assert.Equal(video.OutputSha256, scanner.Request.Checksum);
        Assert.Equal(factory.Production.Content, scanner.Request.Content);
        var action = await Publish(c, video);
        await ApprovePublication(c, action); await Dispatch();
        factory.Publisher.Verification = "succeeded"; await Dispatch();
        Assert.Equal("delivered", (await ActionRow(action.Id)).Status);
        Assert.Equal(1, factory.Publisher.Calls);
        Assert.Equal(scanner.Request.Content, factory.Publisher.Uploaded);
    }
    private async Task<MarketingVideoDto> PublicationVideo(HttpClient c, bool approve = true, bool scan = true)
    {
        await factory.ExecuteDbContextAsync(async db =>
        {
            var b = await db.MarketingContentBriefs.IgnoreQueryFilters().SingleAsync(x => x.Id == brief); b.Submit(); b.Review(true);
            connection = Guid.NewGuid();
            db.MarketingChannelConnections.Add(new(connection, company, "meta", "fixture-account", "Fixture Meta", VideoCapabilities, $"companies/{company:N}/marketing/meta/test", await db.Users.Select(x => x.Id).FirstAsync()));
            db.MarketingChannelDestinations.Add(new(Guid.NewGuid(), company, connection, "123", "Fixture Page", "facebook_page", VideoCapabilities, null));
            await db.SaveChangesAsync();
        });
        var row = await Create(c, new(3)); factory.Production.Completed = true; await Work(row.Id); row = Assert.Single(await Videos(c));
        if (scan) await AddScan(row, "passed");
        if (approve)
        {
            var review = await Review(c, row);
            var response = await c.PostAsJsonAsync($"api/marketing/videos/{row.Id}/approve", new ApproveMarketingVideoRequest(review.ApprovalId, review.Token, Guid.NewGuid(), true));
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync()); row = Assert.Single(await Videos(c));
        }
        return row;
    }
    private Task AddScan(MarketingVideoDto row, string state) => factory.ExecuteDbContextAsync(async db =>
    {
        db.MarketingCreativeAssetScans.Add(new(Guid.NewGuid(), company, row.AssetId!.Value, "fixture", Guid.NewGuid().ToString(), "test-v1", state, "fixture", "{}", DateTime.UtcNow.AddSeconds(1)));
        await db.SaveChangesAsync();
    });
    private PublishMarketingVideoRequest PublishRequest(MarketingVideoDto row, DateTime? at = null) => new(connection, "123", "Write your next story", row.OutputSha256, at);
    private async Task<MarketingChannelActionDto> Publish(HttpClient c, MarketingVideoDto row, DateTime? at = null)
    {
        var result = await c.PostAsJsonAsync($"api/marketing/videos/{row.Id}/publications", PublishRequest(row, at));
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync()); return (await result.Content.ReadFromJsonAsync<MarketingChannelActionDto>())!;
    }
    private async Task ApprovePublication(HttpClient c, MarketingChannelActionDto action)
    {
        var approval = (await c.GetFromJsonAsync<ApprovalRequestDto>($"api/companies/{company}/approvals/{action.ApprovalRequestId}"))!;
        var decision = await c.PostAsJsonAsync($"api/companies/{company}/approvals/{approval.Id}/decisions", new ApprovalDecisionCommand(approval.Id, "approve", ClientRequestId: Guid.NewGuid(), ReviewToken: approval.Review!.Token));
        Assert.True(decision.IsSuccessStatusCode, await decision.Content.ReadAsStringAsync());
        var sync = await c.PostAsJsonAsync($"api/marketing/channel-actions/{action.Id}/synchronize-approval", new {});
        Assert.True(sync.IsSuccessStatusCode, await sync.Content.ReadAsStringAsync());
    }
    private Task Dispatch(DateTime? at = null) => factory.ExecuteScopeAsync(s => s.ServiceProvider.GetRequiredService<IMarketingChannelDispatchService>().DispatchDueAsync(at ?? DateTime.UtcNow, 20, CancellationToken.None));
    private async Task<MarketingChannelAction> ActionRow(Guid id)
    {
        MarketingChannelAction? row = null;
        await factory.ExecuteDbContextAsync(async db => row = await db.MarketingChannelActions.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == company && x.Id == id)); return row!;
    }
    [Fact]
    public async Task Video_publication_requires_separate_approval_and_uploads_exact_bytes_once_then_verifies()
    {
        await Seed(); using var c = Client(); var video = await PublicationVideo(c); var action = await Publish(c, video);
        Assert.Equal("awaiting_approval", action.Status); Assert.Equal(action.Id, (await Publish(c, video)).Id);
        await Dispatch(); Assert.Equal(0, factory.Publisher.Calls);
        await ApprovePublication(c, action); await Dispatch(); await Dispatch();
        Assert.Equal(1, factory.Publisher.Calls); Assert.Equal(factory.Production.Content, factory.Publisher.Uploaded);
        Assert.Equal("dispatched", (await ActionRow(action.Id)).Status);
        factory.Publisher.Verification = "succeeded"; await Dispatch();
        Assert.Equal("delivered", (await ActionRow(action.Id)).Status); Assert.Equal("123456789", (await ActionRow(action.Id)).ProviderReference);
        Assert.Equal(action.Id, (await Publish(c, video)).Id); Assert.Equal(1, factory.Publisher.Calls);
    }
    [Theory]
    [InlineData(false, true)] [InlineData(true, false)]
    public async Task Unapproved_or_unscanned_video_cannot_request_publication(bool approve, bool scan)
    {
        await Seed(); using var c = Client(); var row = await PublicationVideo(c, approve, scan);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync($"api/marketing/videos/{row.Id}/publications", PublishRequest(row))).StatusCode);
        await Dispatch(); Assert.Equal(0, factory.Publisher.Calls);
    }
    [Theory]
    [InlineData("media")] [InlineData("revision")] [InlineData("scan")]
    public async Task Changed_video_or_safety_evidence_after_publication_approval_blocks_dispatch(string change)
    {
        await Seed(); using var c = Client(); var row = await PublicationVideo(c); var action = await Publish(c, row); await ApprovePublication(c, action);
        if (change == "revision") await Revise(c, row); else if (change == "scan") await AddScan(row, "failed"); else await Mutate(row.Id, "media");
        await Dispatch(); Assert.Equal(0, factory.Publisher.Calls); Assert.Equal("failed", (await ActionRow(action.Id)).Status);
    }
    [Fact]
    public async Task Ambiguous_outcome_is_retained_and_never_replayed()
    {
        await Seed(); using var c = Client(); var row = await PublicationVideo(c); var action = await Publish(c, row); await ApprovePublication(c, action);
        factory.Publisher.Outcome = "ambiguous"; await Dispatch(); await Dispatch(DateTime.UtcNow.AddDays(1));
        Assert.Equal("ambiguous", (await ActionRow(action.Id)).Status); Assert.Equal(1, factory.Publisher.Calls);
        Assert.Equal(action.Id, (await Publish(c, row)).Id);
    }
    [Fact]
    public async Task Rate_limit_is_delayed_and_scheduled_publication_waits_until_due()
    {
        await Seed(); using var c = Client(); var row = await PublicationVideo(c); var due = DateTime.UtcNow.AddHours(1);
        var action = await Publish(c, row, due); await ApprovePublication(c, action); await Dispatch(); Assert.Equal(0, factory.Publisher.Calls);
        factory.Publisher.Outcome = "retryable"; await Dispatch(due.AddSeconds(1)); Assert.Equal(1, factory.Publisher.Calls);
        await factory.ExecuteDbContextAsync(async db => { var a = await db.MarketingChannelActions.IgnoreQueryFilters().SingleAsync(x => x.Id == action.Id); db.Entry(a).Property(x => x.UpdatedUtc).CurrentValue = due.AddSeconds(1); await db.SaveChangesAsync(); });
        await Dispatch(due.AddSeconds(2)); Assert.Equal(1, factory.Publisher.Calls); Assert.Equal("retry_scheduled", (await ActionRow(action.Id)).Status);
        factory.Publisher.Outcome = "succeeded"; await Dispatch(due.AddHours(1)); Assert.Equal(2, factory.Publisher.Calls);
    }
    [Fact]
    public async Task Publication_is_company_scoped_and_invalid_caption_or_time_is_rejected()
    {
        await Seed(); using var c = Client(); var row = await PublicationVideo(c); using var foreign = Client(other);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsJsonAsync($"api/marketing/videos/{row.Id}/publications", PublishRequest(row))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"api/marketing/videos/{row.Id}/publications", PublishRequest(row) with { Caption = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"api/marketing/videos/{row.Id}/publications", PublishRequest(row, DateTime.UtcNow.AddHours(-1)))).StatusCode);
    }
    [Fact]
    public async Task Interrupted_upload_recovers_as_ambiguous_without_resending()
    {
        await Seed(); using var c = Client(); var row = await PublicationVideo(c); var action = await Publish(c, row); await ApprovePublication(c, action);
        await factory.ExecuteDbContextAsync(async db => { var a = await db.MarketingChannelActions.IgnoreQueryFilters().SingleAsync(x => x.Id == action.Id); a.ClaimForDispatch(); db.Entry(a).Property(x => x.UpdatedUtc).CurrentValue = DateTime.UtcNow.AddHours(-1); await db.SaveChangesAsync(); });
        await Dispatch(); Assert.Equal("ambiguous", (await ActionRow(action.Id)).Status); Assert.Equal(0, factory.Publisher.Calls);
    }
}
