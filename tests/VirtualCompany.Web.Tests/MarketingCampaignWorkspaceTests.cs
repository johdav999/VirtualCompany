using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Bunit;
using VirtualCompany.Api.Tests;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Shared.Contracts.Marketing;
using VirtualCompany.Web.Components.Marketing;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class MarketingCampaignWorkspaceTests
{
    [Fact]
    public async Task Content_uses_its_own_endpoint_and_only_returns_the_campaigns_briefs()
    {
        var company = Guid.NewGuid();
        var campaign = Guid.NewGuid();
        var brief = new MarketingContentBriefViewModel(Guid.NewGuid(), campaign, null, "Demo", "Request a demo", "Buyers",
            "website", "sv-SE", "Clear", "Book", null, "draft", 1, []);
        var calls = new List<string>();
        var transport = Transport(request =>
        {
            calls.Add(request.RequestUri!.AbsolutePath);
            Assert.Equal(company.ToString(), request.Headers.GetValues("X-Company-Id").Single());
            return Json(new[] { brief, brief with { Id = Guid.NewGuid(), CampaignId = Guid.NewGuid() } });
        });
        var result = await new MarketingApiClient(transport, false).GetWorkspaceSectionAsync(company, "Content", campaign);
        Assert.Equal(brief.Id, Assert.Single(result.Content).Id);
        Assert.Equal(new[] { "/api/marketing/content" }, calls);
    }

    [Theory]
    [InlineData("en-GB", "Next decision", "Choose what to publish and when")]
    [InlineData("sv-SE", "Nästa beslut", "Välj vad som ska publiceras och när")]
    public void Campaign_decision_links_to_its_own_calendar(string culture, string label, string decision)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
            var company = Guid.NewGuid(); var campaign = Guid.NewGuid(); var now = DateTime.UtcNow;
            var brief = new MarketingContentBriefViewModel(Guid.NewGuid(), campaign, null, "Demo", "Trial", "Buyers",
                "website", "sv-SE", "Clear", "Book", null, "approved", 1, []);
            var data = new MarketingCampaignReviewViewModel(company, now, null, [brief], [], [], []);
            var transport = Transport(_ => Json(data));
            context.Services.AddSingleton(new MarketingOperationalApiClient(transport, false));
            context.Services.AddSingleton(new MarketingApiClient(transport, false));
            context.ComponentFactories.AddStub<MarketingAcquisitionPanel>();
            context.ComponentFactories.AddStub<MarketingNewCampaign>();
            context.ComponentFactories.AddStub<MarketingCampaignGoalEditor>();
            var row = new MarketingCampaignCard(campaign, "Demo campaign", "planning", "leads", 10, "count", now, 100, "EUR", now);
            var view = context.RenderComponent<MarketingCampaignsWorkspace>(ps => ps.Add(x => x.CompanyId, company)
                .Add(x => x.SelectedId, campaign).Add(x => x.Campaigns, new[] { row })
                .Add(x => x.SectionLink, section => $"/marketing?section={section}&campaignId={campaign}")
                .Add(x => x.WithCompany, path => path));
            view.WaitForAssertion(() =>
            {
                var action = view.Find(".decision-card");
                Assert.Contains(label, action.TextContent); Assert.Contains(decision, action.TextContent);
                Assert.Contains($"section=Calendar&campaignId={campaign}", action.QuerySelector("a")!.GetAttribute("href"));
            });
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    private static CompanyApiTransport Transport(Func<HttpRequestMessage, HttpResponseMessage> handle) =>
        new(new HttpClient(new Handler(handle)) { BaseAddress = new Uri("http://localhost/") });
    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(handle(request));
    }
}
