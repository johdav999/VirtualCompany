using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Shared.Contracts.Marketing;
using VirtualCompany.Web.Components.Marketing;
using VirtualCompany.Web.Services;
using VirtualCompany.Web.Localization.Formatting;

namespace VirtualCompany.Web.Tests;

public sealed class MarketingVideoVersionReviewTests
{
    private static TestContext Context(VideoTransport transport)
    {
        var c = new TestContext(); c.Services.AddLocalization();
        c.Services.AddSingleton<ILocalDateTimeFormatter, LocalDateTimeFormatter>();
        c.Services.AddSingleton<INumberFormatter, NumberFormatter>(); c.Services.AddSingleton<IMoneyFormatter, MoneyFormatter>();
        c.Services.AddSingleton(new MarketingApiClient(transport, false)); return c;
    }
    private static MarketingVideoDto Video(Guid id, Guid family, int number, Guid? parent = null) => new(id, Guid.NewGuid(), 1, null,
        "Prosa", "ready", 100, null, null, id, 12, "portrait", "template", false, "{}", DateTime.UtcNow, DateTime.UtcNow,
        family, number, parent, "Shorten headline", new string('a', 64));
    [Fact]
    public void Comparison_preserves_both_players_and_revision_submits_explicit_edits_with_feedback()
    {
        var transport = new VideoTransport(); using var context = Context(transport);
        var family = Guid.NewGuid(); var before = Video(family, family, 1); var current = Video(Guid.NewGuid(), family, 2, family);
        var changed = 0;
        var panel = context.RenderComponent<MarketingVideoVersionReview>(p => p.Add(x => x.CompanyId, transport.Company)
            .Add(x => x.Job, current).Add(x => x.Versions, new[] { current, before }).Add(x => x.CurrentBriefVersion, 1)
            .Add(x => x.Changed, () => changed++));
        Assert.Equal(2, panel.FindAll("video").Count);
        Assert.Contains(before.Id.ToString(), panel.FindAll("video")[0].GetAttribute("src"));
        panel.FindAll("button").Single(x => x.TextContent == "Request changes").Click();
        panel.Find("textarea").Input("Make headline shorter");
        panel.Find("input[maxlength='72']").Input("Write now");
        panel.FindAll("button").Single(x => x.TextContent == "Create revised video").Click();
        panel.WaitForAssertion(() => Assert.NotNull(transport.Revision));
        Assert.Equal("Write now", transport.Revision!.Headline); Assert.Equal("Make headline shorter", transport.Revision.Feedback);
        Assert.Equal(current.OutputSha256, transport.Revision.ExpectedChecksum); Assert.Equal(1, changed);
    }
    [Fact]
    public void Approval_requires_picture_and_sound_confirmation_and_sends_the_review_token()
    {
        var transport = new VideoTransport(); using var context = Context(transport);
        var current = Video(Guid.NewGuid(), Guid.NewGuid(), 2);
        var panel = context.RenderComponent<MarketingVideoVersionReview>(p => p.Add(x => x.CompanyId, transport.Company)
            .Add(x => x.Job, current).Add(x => x.Versions, new[] { current }).Add(x => x.CurrentBriefVersion, 1));
        panel.FindAll("button").Single(x => x.TextContent == "Review for approval").Click();
        panel.WaitForAssertion(() => Assert.Contains("I reviewed picture and sound", panel.Markup));
        // EventCallback dispatch can briefly rerender the parent with its old read model before refresh completes.
        panel.SetParametersAndRender(p => p.Add(x => x.Job, current));
        Assert.Contains("I reviewed picture and sound", panel.Markup);
        var approve = panel.FindAll("button").Single(x => x.TextContent == "Approve version 2");
        Assert.True(approve.HasAttribute("disabled")); panel.Find("input[type=checkbox]").Change(true);
        panel.WaitForAssertion(() => Assert.False(panel.FindAll("button").Single(x => x.TextContent == "Approve version 2").HasAttribute("disabled")));
        panel.FindAll("button").Single(x => x.TextContent == "Approve version 2").Click();
        panel.WaitForAssertion(() => Assert.NotNull(transport.Approval));
        Assert.True(transport.Approval!.ReviewedPictureAndSound); Assert.Equal("bound-review-token", transport.Approval.ReviewToken);
        Assert.NotEqual(Guid.Empty, transport.Approval.ClientRequestId);
    }
    [Fact]
    public void Historical_versions_have_no_approval_or_revision_commands()
    {
        var transport = new VideoTransport(); using var context = Context(transport);
        var current = Video(Guid.NewGuid(), Guid.NewGuid(), 1) with { IsLatest = false, ApprovalState = "superseded", ApprovedUtc = DateTime.UtcNow };
        var panel = context.RenderComponent<MarketingVideoVersionReview>(p => p.Add(x => x.CompanyId, transport.Company)
            .Add(x => x.Job, current).Add(x => x.CurrentBriefVersion, 1));
        Assert.Empty(panel.FindAll("button")); Assert.Contains("Approval superseded", panel.Markup);
    }
    private sealed class VideoTransport : ICompanyApiTransport
    {
        public Guid Company = Guid.NewGuid(); public Uri? BaseAddress => new("http://fixture/");
        public ReviseMarketingVideoRequest? Revision; public ApproveMarketingVideoRequest? Approval;
        public async Task<HttpResponseMessage> SendAsync(Guid company, HttpMethod method, string uri, HttpContent? content, CancellationToken ct)
        {
            Assert.Equal(Company, company); object result;
            if (uri.EndsWith("approval-review")) result = new MarketingVideoApprovalReview(Guid.NewGuid(), "bound-review-token", true, false, 2, new string('a', 64), "manager", "Exact version review");
            else
            {
                if (uri.EndsWith("revisions")) Revision = await content!.ReadFromJsonAsync<ReviseMarketingVideoRequest>(ct);
                else Approval = await content!.ReadFromJsonAsync<ApproveMarketingVideoRequest>(ct);
                result = Video(Guid.NewGuid(), Guid.NewGuid(), 3);
            }
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(result) };
        }
    }
}
