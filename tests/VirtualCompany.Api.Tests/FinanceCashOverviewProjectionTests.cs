using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Companies;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed class FinanceCashOverviewProjectionTests
{
    private static readonly DateOnly Cutoff = new(2026, 12, 9);
    private static readonly DateTime CutoffUtc = Cutoff.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

    [Fact]
    public void Daily_brief_ranks_shortfalls_and_links_obligations_and_blocked_work()
    {
        var companyId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var taskId = Guid.NewGuid();
        var report = Report(companyId, billId, invoiceId);
        var taskLink = $"/work?companyId={companyId:D}&taskId={taskId:D}";
        var work = new TreasuryWorkspaceDto
        {
            CompanyId = companyId,
            Tasks = [new(taskId, "Confirm provider statement", null, "high", "awaiting_approval", null,
                "Assigned finance reviewer", taskLink)]
        };

        var result = FinanceCashOverviewProjection.Project(report, work, [], dailyBrief: true, swedish: false);

        var forecast = Assert.Single(result.Forecasts);
        Assert.Equal(Cutoff.AddDays(1), forecast.FirstShortfallDate);
        Assert.Equal(-20m, forecast.LowestProjectedCash);
        Assert.Equal(30m, forecast.ProjectedCash);
        Assert.Equal(30m, forecast.Days[^1].Baseline);
        Assert.Equal("stale_or_undated", forecast.CashEvidenceState);
        Assert.True(Assert.Single(result.Balances).IsOlderThanCutoff);
        Assert.Equal("cash_shortfall", result.Items[0].Kind);
        Assert.Contains(result.Items, item => item.RecordId == taskId && item.Owner == "Assigned finance reviewer" &&
            item.NavigationTarget == taskLink);
        Assert.Contains(result.Items, item => item.RecordId == invoiceId && item.Kind == "overdue_receivable" &&
            item.NavigationTarget.Contains($"/finance/invoices/{invoiceId:D}?companyId={companyId:D}", StringComparison.Ordinal));
        Assert.Contains(result.Items, item => item.RecordId == billId && item.Kind == "supplier_payment_due" &&
            item.NavigationTarget.Contains($"/finance/supplier-bills/{billId:D}?companyId={companyId:D}", StringComparison.Ordinal));
    }

    [Fact]
    public void Hypothetical_adjustment_has_its_own_path_and_leaves_baseline_unchanged()
    {
        var report = Report(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var result = FinanceCashOverviewProjection.Project(report, null,
            [new(Cutoff.AddDays(1), 25m, "Earlier expected receipt")], dailyBrief: false, swedish: true);

        var forecast = Assert.Single(result.Forecasts);
        Assert.Equal(-20m, forecast.Days[1].Baseline);
        Assert.Equal(5m, forecast.Days[1].Scenario);
        Assert.Equal(30m, forecast.ProjectedCash);
        Assert.Equal(55m, forecast.ScenarioEndingCash);
        Assert.Null(forecast.FirstScenarioShortfallDate);
        Assert.Equal(30m, Assert.Single(report.Totals).ProjectedCash);
        Assert.Single(result.HypotheticalAdjustments);
        Assert.Contains("Hypotetiska justeringar", result.ForecastAssumptions, StringComparison.Ordinal);
    }

    [Fact]
    public void Expected_subscriptions_create_a_separate_cash_path_and_link_the_agreement()
    {
        var company = Guid.NewGuid();
        var report = Report(company, Guid.NewGuid(), Guid.NewGuid());
        var agreement = Guid.NewGuid();
        var path = $"/finance/supplier-subscriptions?companyId={company:D}&subscriptionId={agreement:D}";
        var subscriptions = new SupplierSubscriptionChargeProjection(
            [new(agreement, "Workspace", "Supplier", Cutoff.AddDays(2), 25m, "SEK", CutoffUtc, path)],
            false, false, 0, 1, "Estimated from active agreements.");

        var result = FinanceCashOverviewProjection.Project(report, null, [], dailyBrief: false, swedish: false, subscriptions: subscriptions);

        var currency = Assert.Single(result.Forecasts);
        Assert.Equal(130m, currency.ExpectedOutflows);
        Assert.Equal(25m, currency.EstimatedSubscriptionOutflows);
        Assert.Equal(30m, currency.ProjectedCash);
        Assert.Equal(5m, currency.SubscriptionAdjustedEndingCash);
        Assert.Equal(-20m, currency.Days[1].WithExpectedSubscriptions);
        Assert.Equal(5m, currency.Days[2].WithExpectedSubscriptions);
        var reply = FinanceCashOverviewChatReply.Render(result, dailyBrief: false, swedish: false);
        Assert.Contains("Expected subscription charges", reply, StringComparison.Ordinal);
        Assert.Contains("Ending cash including estimates SEK 5.00", reply, StringComparison.Ordinal);
        Assert.Contains(path, reply, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_balance_does_not_make_a_forecast_zero_or_mix_currencies()
    {
        var baseReport = Report(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var report = baseReport with
        {
            CurrencyFilter = null,
            Totals = [.. baseReport.Totals, new("GBP", 90m, 0m, 0m, 0m, null, 90m, 0m, null)],
            CoverageGaps = ["No GBP balance evidence is available."]
        };

        var result = FinanceCashOverviewProjection.Project(report, null, [], dailyBrief: true, swedish: false);

        Assert.True(result.WorkCoverageIncomplete);
        Assert.Contains("No GBP balance evidence is available.", result.CoverageGaps);
        Assert.Contains(result.Forecasts, forecast => forecast.Currency == "SEK" && forecast.ProjectedCash == 30m);
        var gbp = Assert.Single(result.Forecasts, forecast => forecast.Currency == "GBP");
        Assert.Equal("missing", gbp.CashEvidenceState);
        Assert.Null(gbp.ProjectedCash);
        Assert.All(gbp.Days, day => Assert.Null(day.Baseline));
        Assert.Contains(result.Items, item => item.Kind == "cash_evidence" && item.Currency == "GBP");
    }

    [Fact]
    public void Chat_uses_the_retained_amounts_and_preserves_safe_company_scoped_links()
    {
        var companyId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var result = FinanceCashOverviewProjection.Project(Report(companyId, billId, Guid.NewGuid()), null,
            [new(Cutoff.AddDays(1), 25m, "Earlier expected receipt")], dailyBrief: false, swedish: false);
        var invalid = result.Items[^1] with { NavigationTarget = $"/work?companyId={otherCompanyId:D}" };

        var reply = FinanceCashOverviewChatReply.Render(result with { Items = [.. result.Items, invalid] },
            dailyBrief: false, swedish: false);

        Assert.Contains("Available cash SEK 100.00", reply, StringComparison.Ordinal);
        Assert.Contains("Projected ending cash SEK 30.00", reply, StringComparison.Ordinal);
        Assert.Contains("Hypothetical ending cash SEK 55.00", reply, StringComparison.Ordinal);
        Assert.Contains("Starting balance evidence is old or undated", reply, StringComparison.Ordinal);
        Assert.Contains($"/finance/supplier-bills/{billId:D}?companyId={companyId:D}", reply, StringComparison.Ordinal);
        Assert.DoesNotContain(otherCompanyId.ToString("D"), reply, StringComparison.Ordinal);
    }

    private static FinanceOperationalReportDto Report(Guid companyId, Guid billId, Guid invoiceId)
    {
        var bill = new FinanceObligationRowDto(billId, "bill", "Bill 26", "Supplier", CutoffUtc.AddDays(1), 0,
            "current", 130m, "SEK", "booked", CutoffUtc,
            $"/finance/supplier-bills/{billId:D}?companyId={companyId:D}");
        var invoice = new FinanceObligationRowDto(invoiceId, "invoice", "Invoice 10", "Customer", CutoffUtc.AddDays(-1), 1,
            "past_due_1_30", 10m, "SEK", "booked", CutoffUtc,
            $"/finance/invoices/{invoiceId:D}?companyId={companyId:D}");
        var futureInvoiceId = Guid.NewGuid();
        var futureInvoice = invoice with
        {
            Id = futureInvoiceId,
            Number = "Invoice 11",
            DueUtc = CutoffUtc.AddDays(2),
            DaysOverdue = 0,
            Bucket = "current",
            RemainingAmount = 50m,
            DeepLink = $"/finance/invoices/{futureInvoiceId:D}?companyId={companyId:D}"
        };

        return new(companyId, Cutoff, CutoffUtc, Cutoff.AddDays(2), "UTC", "finance-operational/1.0",
            "Booked obligations", "Retained balances", "SEK", null, [invoice, futureInvoice], [bill],
            [new("SEK", 60m, 10m, 130m, 0m, 100m, 60m, 130m, 30m)],
            [new(Guid.NewGuid(), "Cash", 100m, "SEK", CutoffUtc.AddDays(-1), "Retained balance")], []);
    }
}
