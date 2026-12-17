using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Shared.Contracts.Products;
using VirtualCompany.Web.Pages.Products;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class ProductPlanningWorkspaceTests
{
    [Fact]
    public void Overview_shows_available_offer_feedback_and_first_open_action()
    {
        using var fixture = new PlanningFixture();
        var cut = fixture.Render(roadmap: false);

        Assert.Equal("PC license", cut.Find(".planning-offer a").TextContent.Trim());
        Assert.EndsWith($"revisionId={fixture.ApprovedOffer.RevisionId:D}", cut.Find(".planning-offer a").GetAttribute("href"));
        Assert.DoesNotContain("Draft offer", cut.Markup);
        Assert.Contains("Customer asked for team licensing", cut.Find(".planning-feedback-entry").TextContent);
        Assert.Contains("CSV export requested", cut.Markup);
        var supportLink = cut.Find(".planning-feedback-source a[href^='/support/cases/']");
        Assert.Contains(fixture.SupportId.ToString("D"), supportLink.GetAttribute("href"));
        var salesLink = cut.Find(".planning-feedback-source a[href^='/app/sales/deals/']");
        Assert.EndsWith($"tab=activity#feedback-source-{fixture.NoteId:D}", salesLink.GetAttribute("href"));
        Assert.Contains("Investigate team licensing", cut.Find(".planning-next").TextContent);
        Assert.DoesNotContain("Completed review", cut.Markup);
        Assert.Empty(cut.FindAll(".roadmap-board"));
        var tracker = cut.Find(".planning-next a");
        Assert.Equal(PlanningFixture.TrackerUrl, tracker.GetAttribute("href"));
        Assert.Equal("_blank", tracker.GetAttribute("target"));
        Assert.Equal("noopener noreferrer", tracker.GetAttribute("rel"));
    }

    [Fact]
    public void Roadmap_combines_product_and_owner_filters_and_can_show_completed_items()
    {
        using var fixture = new PlanningFixture();
        var cut = fixture.Render(roadmap: true);

        Assert.Equal(new[] { "Now", "Next", "Later" }, cut.FindAll(".roadmap-lane h2").Select(x => x.TextContent.Trim()));
        Assert.Contains("Investigate team licensing", cut.FindAll(".roadmap-lane")[0].TextContent);
        Assert.Contains("Improve onboarding", cut.FindAll(".roadmap-lane")[1].TextContent);
        Assert.DoesNotContain("Completed review", cut.Markup);
        Assert.Null(cut.FindAll(".roadmap-lane")[1].QuerySelector("a"));

        cut.FindAll(".roadmap-filter select")[0].Change(fixture.ApprovedOffer.ProductId.ToString("D"));
        Assert.DoesNotContain("Improve onboarding", cut.Markup);
        cut.FindAll(".roadmap-filter select")[1].Change(fixture.OtherOwnerId.ToString("D"));
        Assert.DoesNotContain("Investigate team licensing", cut.Markup);
        cut.Find(".roadmap-toggle input").Change(true);
        Assert.Contains("Completed review", cut.Markup);
    }

    private sealed class PlanningFixture : IDisposable
    {
        public const string TrackerUrl = "https://tracker.example.test/items/42";
        private readonly Guid companyId = Guid.NewGuid();
        private readonly Guid ownerId = Guid.NewGuid();
        public Guid OtherOwnerId { get; } = Guid.NewGuid();
        public Guid SupportId { get; } = Guid.NewGuid();
        public Guid NoteId { get; } = Guid.NewGuid();
        public OfferingRevisionDto ApprovedOffer { get; }
        private readonly TestContext context;
        private readonly HttpClient client;
        private readonly CatalogDto catalog;

        public PlanningFixture()
        {
            var north = Guid.NewGuid();
            var coast = Guid.NewGuid();
            ApprovedOffer = Offer(north, "Nordljus", "PC license", true);
            catalog = new(true, [ApprovedOffer, Offer(north, "Nordljus", "Draft offer", false), Offer(coast, "Skärgård", "Coast license", true)]);
            var timestamp = new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);
            var planning = new ProductPlanningDto(true, [new(Guid.NewGuid(), north, "Customer asked for team licensing", timestamp)],
                [new(Guid.NewGuid(), north, "Investigate team licensing", "Interview two resellers", ownerId, "Anna",
                    ProductRoadmapHorizon.Now, false, TrackerUrl, timestamp),
                 new(Guid.NewGuid(), coast, "Improve onboarding", "Try the new instructions", OtherOwnerId, "Erik",
                    ProductRoadmapHorizon.Next, false, "javascript:alert(1)", timestamp),
                 new(Guid.NewGuid(), north, "Completed review", "Publish a summary", OtherOwnerId, "Erik",
                    ProductRoadmapHorizon.Now, true, null, timestamp.AddHours(1))],
                [new(ownerId, "Anna"), new(OtherOwnerId, "Erik")])
            {
                LinkedFeedback = [
                    new(SupportId, north, ProductFeedbackSourceKind.SupportCase, "CSV export requested", timestamp.AddHours(-1), "SUP-42 · Exports"),
                    new(NoteId, north, ProductFeedbackSourceKind.SalesNote, "A customer asked about licensing", timestamp.AddHours(-2), null, Guid.NewGuid())]
            };
            client = new(new PlanningHandler(companyId, planning)) { BaseAddress = new Uri("http://localhost/") };
            context = new TestContext().AddVirtualCompanyWebPresentationServices();
            context.Services.AddSingleton(new ProductsApiClient(new CompanyApiTransport(client), false));
        }

        public IRenderedComponent<ProductsPlanning> Render(bool roadmap) => context.RenderComponent<ProductsPlanning>(p => p
            .Add(x => x.CompanyId, companyId).Add(x => x.Catalog, catalog)
            .Add(x => x.FormatPrice, _ => "199 SEK").Add(x => x.ShowRoadmap, roadmap));

        private OfferingRevisionDto Offer(Guid productId, string productName, string offerName, bool approved) => new(
            productId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, productName, productName, "product", "Description",
            "Capabilities", "Limitations", null, ownerId, offerName, offerName, "Summary", "Conditions", "license", "fixed",
            199m, "SEK", "inclusive", null, null, null, null, approved ? "approved" : "draft", null, approved, null);

        public void Dispose()
        {
            context.Dispose();
            client.Dispose();
        }
    }

    private sealed class PlanningHandler(Guid companyId, ProductPlanningDto planning) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"/api/companies/{companyId:D}/products/planning", request.RequestUri!.AbsolutePath);
            Assert.Equal(companyId.ToString("D"), request.Headers.GetValues("X-Company-Id").Single());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(planning) });
        }
    }
}
