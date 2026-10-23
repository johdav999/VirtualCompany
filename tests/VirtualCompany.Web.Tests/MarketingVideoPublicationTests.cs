using System.Net;
using System.Net.Http.Json;
using Bunit;
using VirtualCompany.Web.Localization.Formatting;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Shared.Contracts.Marketing;
using VirtualCompany.Web.Components.Marketing;
using VirtualCompany.Web.Services;
namespace VirtualCompany.Web.Tests;
public sealed class MarketingVideoPublicationTests
{
    [Theory]
    [InlineData("marketing_channel_action", "Marketing publication requires approval")]
    [InlineData("marketing_video_review", "Video version requires creative approval")]
    public void Marketing_approval_is_presented_as_the_correct_decision(string target, string expected)
    {
        var view = ApprovalPresentationFormatter.Format(new ApprovalRequestViewModel { TargetEntityType = target, Status = "pending" });
        Assert.Equal(expected, view.DisplayTitle); Assert.DoesNotContain("payment", view.DisplayDecisionSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Exceeds", view.DisplayReason); Assert.Null(view.DisplayAmount);
    }
    private sealed class Transport : ICompanyApiTransport
    {
        public Guid Company = Guid.NewGuid(), Connection = Guid.NewGuid(), Destination = Guid.NewGuid(), Video = Guid.NewGuid();
        public string Scan = "passed", State = "awaiting_approval"; public string? Failure, Reference; public int Resumes; public PublishMarketingVideoRequest? Request;
        public Uri? BaseAddress => new("http://fixture/");
        public async Task<HttpResponseMessage> SendAsync(Guid company, HttpMethod method, string uri, HttpContent? content, CancellationToken ct)
        {
            Assert.Equal(Company, company); object data;
            if (uri.EndsWith("resume")) { Resumes++; State="queued"; Failure=null; data=Action(); }
            else if (uri.EndsWith("publications")) { Request = await content!.ReadFromJsonAsync<PublishMarketingVideoRequest>(ct); data = Action(); }
            else if (uri.EndsWith("channel-connections")) data = new[] { new MarketingChannelConnectionViewModel(Connection, "meta", "Meta", "{}", "connected", "healthy", null, null) };
            else if (uri.EndsWith("channel-destinations")) data = new[] { new MarketingChannelDestinationViewModel(Destination, Connection, "123", "Fixture Page", "facebook_page", "{\"actions\":[\"publish_facebook_video\"]}", "active", DateTime.UtcNow) };
            else if (uri.EndsWith("scans")) data = new[] { new MarketingCreativeAssetScanViewModel(Guid.NewGuid(), Video, "fixture", "scan", "test-v1", Scan, "fixture", "{}", DateTime.UtcNow) };
            else data = Request is null ? Array.Empty<MarketingChannelActionViewModel>() : new[] { Action() };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(data) };
        }
        private MarketingChannelActionViewModel Action() => new(Guid.NewGuid(), Connection, "123", "publish_facebook_video",
            System.Text.Json.JsonSerializer.Serialize(new { videoId = Video, text = Request!.Caption }), Request.ScheduledUtc, State, Guid.NewGuid(), 1, 1, Reference, Failure, 3);
    }
    [Fact]
    public void Form_submits_exact_checksum_and_destination_then_shows_separate_approval()
    {
        var t = new Transport(); using var ctx = new TestContext(); ctx.Services.AddLocalization(); ctx.Services.AddSingleton<ILocalDateTimeFormatter, LocalDateTimeFormatter>(); ctx.Services.AddSingleton<INumberFormatter, NumberFormatter>(); ctx.Services.AddSingleton<IMoneyFormatter, MoneyFormatter>(); ctx.Services.AddSingleton(new MarketingApiClient(t, false));
        var job = new MarketingVideoDto(t.Video, Guid.NewGuid(), 3, null, "Prosa", "ready", 100, null, null, t.Video, 12, "portrait", "template", false, "{}", DateTime.UtcNow, DateTime.UtcNow, OutputSha256: new string('a',64), IsApproved: true);
        var panel = ctx.RenderComponent<MarketingVideoPublication>(p => p.Add(x => x.CompanyId, t.Company).Add(x => x.Job, job));
        panel.WaitForAssertion(() => Assert.Contains("Fixture Page", panel.Markup));
        panel.Find("select").Change(t.Destination.ToString()); panel.Find("textarea").Input("A reviewed caption");
        panel.FindAll("button").Single(x => x.TextContent == "Request publishing approval").Click();
        panel.WaitForAssertion(() => Assert.NotNull(t.Request));
        Assert.Equal(job.OutputSha256, t.Request!.ExpectedChecksum); Assert.Equal("123", t.Request.DestinationReference); Assert.Equal(t.Connection, t.Request.ConnectionId);
        panel.WaitForAssertion(() => Assert.Contains("Awaiting publishing approval", panel.Markup)); Assert.Contains("View publishing approval", panel.Markup);
    }
    [Fact]
    public void Pending_scan_keeps_publish_disabled_and_explains_required_action()
    {
        var t = new Transport { Scan = "pending" }; using var ctx = new TestContext(); ctx.Services.AddLocalization(); ctx.Services.AddSingleton<ILocalDateTimeFormatter, LocalDateTimeFormatter>(); ctx.Services.AddSingleton<INumberFormatter, NumberFormatter>(); ctx.Services.AddSingleton<IMoneyFormatter, MoneyFormatter>(); ctx.Services.AddSingleton(new MarketingApiClient(t, false));
        var job = new MarketingVideoDto(t.Video, Guid.NewGuid(), 3, null, "Prosa", "ready", 100, null, null, t.Video, 12, "portrait", "template", false, "{}", DateTime.UtcNow, DateTime.UtcNow, IsApproved: true);
        var panel = ctx.RenderComponent<MarketingVideoPublication>(p => p.Add(x => x.CompanyId, t.Company).Add(x => x.Job, job));
        panel.WaitForAssertion(() => Assert.Contains("Safety scan: pending", panel.Markup)); panel.Find("select").Change(t.Destination.ToString()); panel.Find("textarea").Input("Caption");
        Assert.True(panel.FindAll("button").Single(x => x.TextContent == "Request publishing approval").HasAttribute("disabled")); Assert.Null(t.Request);
    }

    private static TestContext RecoveryContext(Transport t)
    {
        var ctx=new TestContext();ctx.Services.AddLocalization();ctx.Services.AddSingleton<ILocalDateTimeFormatter,LocalDateTimeFormatter>();ctx.Services.AddSingleton<INumberFormatter,NumberFormatter>();ctx.Services.AddSingleton<IMoneyFormatter,MoneyFormatter>();ctx.Services.AddSingleton(new MarketingApiClient(t,false));return ctx;
    }
    private static MarketingVideoDto RecoveryVideo(Transport t)=>new(t.Video,Guid.NewGuid(),3,null,"Prosa","ready",100,null,null,t.Video,12,"portrait","template",false,"{}",DateTime.UtcNow,DateTime.UtcNow,OutputSha256:new string('a',64),IsApproved:true);
    [Fact]
    public void Failed_connection_offers_safe_resume_of_same_request()
    {
        var t=new Transport{State="failed",Failure="connection_unavailable"};t.Request=new(t.Connection,"123","Approved caption",new string('a',64));using var ctx=RecoveryContext(t);
        var panel=ctx.RenderComponent<MarketingVideoPublication>(p=>p.Add(x=>x.CompanyId,t.Company).Add(x=>x.Job,RecoveryVideo(t)));
        panel.WaitForAssertion(()=>Assert.Contains("Delivery stopped before upload",panel.Markup));panel.FindAll("button").Single(x=>x.TextContent=="Resume after reconnecting").Click();
        panel.WaitForAssertion(()=>Assert.Equal(1,t.Resumes));Assert.Contains("Scheduled for publishing",panel.Markup);
    }
    [Theory]
    [InlineData("ambiguous","provider_outcome_unknown",null,"No provider ID was retained")]
    [InlineData("dispatched","reauthorization_required","123","do not upload again")]
    [InlineData("failed","retry_limit_reached",null,"Automatic retries have stopped")]
    public void Recovery_guidance_never_offers_a_resend_for_uncertain_or_exhausted_actions(string state,string failure,string? reference,string expected)
    {
        var t=new Transport{State=state,Failure=failure,Reference=reference};t.Request=new(t.Connection,"123","Approved caption",new string('a',64));using var ctx=RecoveryContext(t);
        var panel=ctx.RenderComponent<MarketingVideoPublication>(p=>p.Add(x=>x.CompanyId,t.Company).Add(x=>x.Job,RecoveryVideo(t)));
        panel.WaitForAssertion(()=>Assert.Contains(expected,panel.Markup));Assert.DoesNotContain(panel.FindAll("button"),x=>x.TextContent=="Resume after reconnecting");
        if(reference is null)Assert.DoesNotContain(panel.FindAll("button"),x=>x.TextContent=="Verify publication");
    }
}
