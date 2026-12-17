using System.Net.Http.Json;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Sales;

namespace VirtualCompany.Api.Tests;

public sealed class MarketingOutcomeCoverageTests
{
    [Fact]
    public async Task Models_share_an_outcome_and_conflicting_or_unlinked_evidence_stays_out_of_totals()
    {
        using var factory = new TestWebApplicationFactory(new WeeklyWorkspaceFixture.Clock());
        var fixture = await MarketingManagementFixture.Seed(factory);
        var company = fixture.Company.Company;
        await factory.SeedAsync(async db =>
        {
            var measurement = new MarketingMeasurementService(db);
            var second = await measurement.CreateModelAsync(company,
                new("Last", "last_touch", "{}", "Final touch", 30, "coverage:last"), default);
            foreach (var (model, reference, value, key) in new[]
            {
                (fixture.Model, "crm:won:123", 10000m, "a"), (second.Id, "crm:won:123", 10000m, "b"),
                (fixture.Model, "crm:won:124", 1000m, "c"), (second.Id, "crm:won:124", 900m, "d")
            })
                await measurement.RunAttributionAsync(company, new(model, "campaign", fixture.Company.Campaign, value,
                    "SEK", MarketingManagementFixture.Start, MarketingManagementFixture.End, key, reference), default);
        });
        using var http = MarketingManagementFixture.Client(factory, company);
        var rows = await http.GetFromJsonAsync<MarketingAttributionDto[]>("/api/marketing/attribution");
        Assert.NotNull(rows);
        Assert.Equal(10000m, rows.Where(r => r.Unit == "SEK" && r.OutcomeCoverage == "included").Sum(r => r.AttributedValue));
        Assert.Single(rows.Where(r => r.OutcomeReference == "crm:won:123" && r.OutcomeCoverage == "alternative"));
        Assert.All(rows.Where(r => r.OutcomeReference == "crm:won:124"), r => Assert.Equal("conflicting", r.OutcomeCoverage));
        Assert.Contains(rows, r => r.OutcomeCoverage == "unlinked" && r.SubjectType == "campaign");
        Assert.All(rows.Where(r => r.Classification == "configured_rule"), r => Assert.Null(r.Confidence));
    }
}
