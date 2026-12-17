using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Application.Sales;
using VirtualCompany.Infrastructure.Sales;

namespace VirtualCompany.Api.Tests;

public sealed class MarketingCampaignCreationTests
{
    private const string Route = "/api/marketing/campaign-drafts";

    [Fact]
    public async Task A_failed_attempt_after_sales_flush_can_retry_on_the_same_context()
    {
        using var factory = new TestWebApplicationFactory(new WeeklyWorkspaceFixture.Clock());
        var fixture = await WeeklyWorkspaceFixture.Seed(factory);
        await factory.SeedAsync(async db =>
        {
            var service = new MarketingOperationsService(db, campaignDrafts: new FailAfterFirstFlush(new SalesCampaignDraftService(db)));
            var launch = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(2));
            var input = new CreateMarketingCampaign(Guid.NewGuid(), "Retry demo", "Gain inquiries", 3, "inquiry",
                "Buyers", "Demo", "Request a demo", 200, "EUR", "sv-SE", "UTC", launch, launch.AddDays(10), "website");
            await Assert.ThrowsAsync<TimeoutException>(() => service.CreateCampaignAsync(fixture.Company, fixture.Owner, input, default));
            Assert.False(await db.SalesCampaigns.IgnoreQueryFilters().AnyAsync(x => x.Name == input.Name));
            var result = await service.CreateCampaignAsync(fixture.Company, fixture.Owner, input, default);
            Assert.Equal(result, await service.CreateCampaignAsync(fixture.Company, fixture.Owner, input, default));
            Assert.Single(await db.SalesCampaigns.IgnoreQueryFilters().Where(x => x.Name == input.Name).ToListAsync());
            Assert.Single(await db.MarketingContentBriefs.IgnoreQueryFilters().Where(x => x.SalesCampaignId == result.CampaignId).ToListAsync());
        });
    }

    private sealed class FailAfterFirstFlush(ISalesCampaignDraftService inner) : ISalesCampaignDraftService
    {
        private bool _failed;

        public async Task<SalesCampaignDraftResult> CreateDraftAsync(CreateSalesCampaignDraftCommand command, CancellationToken ct)
        {
            var result = await inner.CreateDraftAsync(command, ct);
            if (_failed) return result;
            _failed = true;
            throw new TimeoutException("Simulated interruption after Sales saved its draft.");
        }

        public Task<SalesCampaignDraftResult> PopulateDraftAsync(PopulateSalesCampaignDraftCommand command, CancellationToken ct) =>
            inner.PopulateDraftAsync(command, ct);
    }

    [Fact]
    public async Task Manager_can_create_one_grounded_draft_and_edit_its_versioned_goal()
    {
        using var factory = new TestWebApplicationFactory(new WeeklyWorkspaceFixture.Clock());
        var fixture = await WeeklyWorkspaceFixture.Seed(factory);
        using var http = MarketingManagementFixture.Client(factory, fixture.Company);
        var profile = await http.GetFromJsonAsync<MarketingCampaignDefaults>(Route + "/defaults");
        Assert.NotNull(profile);
        var launch = profile.Today.AddDays(2);
        var request = new CreateMarketingCampaign(Guid.NewGuid(), "Vinterdemo", "Boka tio kvalificerade demonstrationer", 10,
            "sales_accepted_demo", "Inköpsansvariga", "Produktdemonstration", "Boka din demo", 2000, "EUR", "sv-SE",
            "Europe/Stockholm", launch, launch.AddDays(20), "website");
        var first = await http.PostAsJsonAsync(Route, request);
        first.EnsureSuccessStatusCode();
        var created = (await first.Content.ReadFromJsonAsync<MarketingCampaignCreated>())!;
        var replay = await http.PostAsJsonAsync(Route, request);
        replay.EnsureSuccessStatusCode();
        Assert.Equal(created, await replay.Content.ReadFromJsonAsync<MarketingCampaignCreated>());
        Assert.Equal(HttpStatusCode.Conflict, (await http.PostAsJsonAsync(Route, request with { Target = 20 })).StatusCode);
        var goalPath = $"{Route}/{created.CampaignId:D}/goal";
        var original = (await http.GetFromJsonAsync<MarketingCampaignGoalEdit>(goalPath))!;
        Assert.Equal(request.Through, original.TargetOn);
        Assert.Equal(request.Goal, original.Goal);
        Assert.Equal(10, original.Target);
        var originalObjective = await factory.ExecuteDbContextAsync(db => db.SalesCampaignObjectives.IgnoreQueryFilters()
            .Where(x => x.SalesCampaignId == created.CampaignId && x.IsPrimary).Select(x => x.Id).SingleAsync());
        var revised = original with { Target = 12, Budget = 2400 };
        (await http.PutAsJsonAsync(goalPath, revised)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await http.PutAsJsonAsync(goalPath, original)).StatusCode);
        using var forbidden = MarketingManagementFixture.Client(factory, fixture.Company, fixture.ManagerSubject);
        Assert.Equal(HttpStatusCode.Forbidden, (await forbidden.PostAsJsonAsync(Route, request)).StatusCode);
        using var foreign = MarketingManagementFixture.Client(factory, fixture.Foreign);
        Assert.False((await foreign.GetAsync(goalPath)).IsSuccessStatusCode);
        await factory.SeedAsync(async db =>
        {
            var campaign = await db.SalesCampaigns.IgnoreQueryFilters().SingleAsync(x => x.Id == created.CampaignId);
            Assert.Equal(12, campaign.PrimaryObjectiveTarget);
            Assert.Equal(2400, campaign.PlannedBudget);
            Assert.Equal("EUR", campaign.BudgetCurrency);
            Assert.Equal("sv-SE", campaign.CommunicationLanguage);
            Assert.Equal("planning", campaign.LifecycleStatus);
            var objective = await db.SalesCampaignObjectives.IgnoreQueryFilters().SingleAsync(x => x.SalesCampaignId == campaign.Id && x.IsPrimary);
            Assert.Equal(originalObjective, objective.Id);
            Assert.Equal(12, objective.TargetValue);
            var offer = await db.SalesCampaignOffers.IgnoreQueryFilters().SingleAsync(x => x.SalesCampaignId == campaign.Id);
            Assert.Equal(request.Offer, offer.Name);
            var brief = await db.MarketingContentBriefs.IgnoreQueryFilters().SingleAsync(x => x.SalesCampaignId == campaign.Id);
            Assert.Equal(created.BriefId, brief.Id);
            Assert.Equal(request.CallToAction, brief.CallToAction);
            Assert.Equal(request.Channel, brief.Channel);
        });
    }
}
