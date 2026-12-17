using System.Globalization;
using Bunit;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Components.Dashboard;
using VirtualCompany.Web.Localization.Shared;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class DashboardPriorityPanelTests
{
    [Fact]
    public void Summary_has_a_direct_source_link_and_keeps_detail_and_additional_rows_available()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var due = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        var items = Enumerable.Range(1, 6).Select(i => new DashboardPriorityItem(
            i.ToString(), i == 2 ? "marketing" : "finance", $"Recorded item {i}", $"Recorded figure {i}",
            $"/finance/issues/{i}", i == 1 ? "high" : null, "Confirm the source", Owner: "Alice", DueUtc: due)).ToArray();
        var panel = context.RenderComponent<DashboardPriorityPanel>(p => p
            .Add(x => x.Title, "Priorities").Add(x => x.Items, items)
            .Add(x => x.EmptyText, "No recorded priorities").Add(x => x.FilterByArea, true));

        var panelRoot = panel.Find("[data-testid='dashboard-priorities']");
        var row = panelRoot.QuerySelector(".dashboard-priorities__list > article")!;
        Assert.Equal("Recorded item 1", row.QuerySelector("h3")!.TextContent);
        Assert.Equal("finance", row.GetAttribute("data-area"));
        Assert.Equal("/finance/issues/1", row.QuerySelector(".dashboard-priority__action")!.GetAttribute("href"));
        Assert.DoesNotContain("Alice", row.QuerySelector(".dashboard-priority__content")!.TextContent);
        Assert.Contains("Alice", row.QuerySelector(".dashboard-priority__details")!.TextContent);
        Assert.False(row.QuerySelector("details")!.HasAttribute("open"));
        Assert.Equal(5, panelRoot.QuerySelectorAll(":scope > .dashboard-priorities__list > article").Length);
        Assert.Contains("Recorded item 6", panelRoot.QuerySelector(".dashboard-priorities__more")!.TextContent);

        panel.Find("select").Change("marketing");

        var marketing = Assert.Single(panel.FindAll("[data-testid='dashboard-priority']"));
        Assert.Equal("Recorded item 2", marketing.QuerySelector("h3")!.TextContent);
        Assert.Empty(panel.FindAll(".dashboard-priorities__more"));
    }

    [Fact]
    public void Finance_prose_is_localized_and_the_state_comes_from_evidence()
    {
        var original = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("sv-SE");
            var asOf = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);
            var priority = new TodayWorkspacePriorityViewModel("finance:cash", 2, "finance",
                "Near-term liquidity is under pressure", "4282,50 is overdue or due inside the next 14 days.",
                "Finance owner", null, "Review the finance evidence.", asOf, "current", "finance_insight",
                "near_term_liquidity_pressure|company", "/finance?action=open-workspace", false, null, true, 1, SourceState: "low");

            var item = DashboardPriorityPresentation.Recorded(priority, asOf, priority.DeepLink, () => Task.CompletedTask);
            Assert.Equal("Likviditeten är pressad på kort sikt", item.Title);
            Assert.Contains("förfaller inom 14 dagar", item.Evidence);
            Assert.Contains("282,50", item.Evidence);
            Assert.Equal("low", item.Status);
            Assert.Equal("/finance/cash-forecast?horizonDays=14", DashboardPriorityPresentation.ReviewSource(priority));
            Assert.Equal("/finance/other-record", DashboardPriorityPresentation.ReviewSource(priority with { DeepLink = "/finance/other-record" }));

            var overdue = DashboardPriorityPresentation.Recorded(priority with { DueUtc = asOf.AddHours(-1) },
                asOf, priority.DeepLink, () => Task.CompletedTask);
            Assert.Equal("overdue", overdue.Status);
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }
}
