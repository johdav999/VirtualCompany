using VirtualCompany.Infrastructure.Finance;
using VirtualCompany.Shared.Charts;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Finance.Tests;

public sealed class FinanceReportChartTests
{
    [Theory]
    [InlineData(100, -30, 70)]
    [InlineData(100, -150, -50)]
    [InlineData(-100, 150, 50)]
    [InlineData(0, 0, 0)]
    public void Profit_waterfall_reconciles_signed_values_and_does_not_repeat_subtotals(decimal revenue, decimal cost, decimal profit)
    {
        var result = FinanceReportProvider.AttachCharts(Profit(revenue, cost, profit));
        var bridge = Assert.Single(result.Charts!, x => x.Kind == ChartKinds.Waterfall);
        var points = Assert.Single(bridge.Series).Points;
        Assert.True(points[0].IsTotal);
        Assert.True(points[^1].IsTotal);
        Assert.DoesNotContain(points, p => p.Key is "operating" or "before_tax" or "sales");
        Assert.Equal(profit, points.Take(points.Count - 1).Sum(p => p.Value));
        Assert.Equal(profit, points[^1].Value);
        Assert.Contains(result.Charts!, c => c.Kind == ChartKinds.Bar && c.Stacking == ChartStacking.None);
        AssertCellParity(result);
    }

    [Fact]
    public void Inconsistent_profit_total_omits_waterfall_with_reason()
    {
        var result = FinanceReportProvider.AttachCharts(Profit(100, -30, 99));
        Assert.DoesNotContain(result.Charts!, c => c.Kind == ChartKinds.Waterfall);
        Assert.Contains(result.Warnings, w => w.Message.Contains("do not reconcile"));
        AssertCellParity(result);
    }

    [Fact]
    public void Comparisons_keep_null_gaps_and_do_not_manufacture_zeroes()
    {
        var input = Profit(100, -30, 70);
        var section = input.Sections[0];
        input = input with { Sections = [section with { Rows = section.Rows.Select(r => r.Key == "revenue"
            ? r with { Cells = new Dictionary<string, ReportCell>(r.Cells) { ["comparison"] = new(Number: 90, Currency: "SEK") } } : r).ToArray() }] };
        var result = FinanceReportProvider.AttachCharts(input);
        var comparison = result.Charts!.Single(c => c.Kind == ChartKinds.Bar).Series.Single(s => s.Key == "comparison");
        Assert.Equal(90m, comparison.Points.Single(p => p.Key == "revenue").Value);
        Assert.Null(comparison.Points.Single(p => p.Key == "net").Value);
        AssertCellParity(result);
    }

    [Fact]
    public void Positive_expense_groups_create_complete_pie_but_negative_reversals_do_not()
    {
        ReportResult Expenses(decimal staff) => Report("cost_analysis", Section("costs",
            MoneyRow("external", 30), MoneyRow("staff", staff), MoneyRow("tax", 0)));
        var positive = FinanceReportProvider.AttachCharts(Expenses(70));
        var pie = positive.Charts!.Single(c => c.Kind == ChartKinds.Pie);
        Assert.Equal(3, pie.Series.Single().Points.Count);
        Assert.Equal(100m, pie.Series.Single().Points.Sum(p => p.Value));
        AssertCellParity(positive);
        var reversal = FinanceReportProvider.AttachCharts(Expenses(-10));
        Assert.DoesNotContain(reversal.Charts!, c => c.Kind == ChartKinds.Pie);
        Assert.Contains(reversal.Charts!.Single().Series.Single().Points, p => p.Value == -10);
        Assert.Contains(reversal.Warnings, w => w.Message.Contains("Signed reversals"));
        AssertCellParity(reversal);
    }

    [Fact]
    public void Aging_has_stacked_bucket_totals_and_scatter_of_actual_days_in_separate_currencies()
    {
        var result = FinanceReportProvider.AttachCharts(Report("receivables_aging",
            Section("aging_summary", AgingRow("SEK:overdue", "SEK", "Overdue", 120), AgingRow("SEK:current", "SEK", "Current", 80), AgingRow("EUR:overdue", "EUR", "Overdue", 75)),
            Section("obligations", Obligation("a", "SEK", 120, 14), Obligation("b", "SEK", 80, 0), Obligation("c", "EUR", 75, 7))));
        Assert.Equal(4, result.Charts!.Count);
        var stack = result.Charts.Single(c => c.Kind == ChartKinds.Bar && c.Currency == "SEK");
        Assert.Equal(ChartStacking.Normal, stack.Stacking);
        Assert.Equal(200m, stack.Series.Sum(s => s.Points.Single().Value));
        var scatter = result.Charts.Single(c => c.Kind == ChartKinds.Scatter && c.Currency == "EUR");
        Assert.Equal(7m, scatter.Series.Single().Points.Single().X);
        Assert.Equal(75m, scatter.Series.Single().Points.Single().Value);
        AssertCellParity(result);
    }

    [Fact]
    public void Large_scatter_is_omitted_whole_with_reason_and_source_rows_preserved()
    {
        var rows = Enumerable.Range(0, 201).Select(i => Obligation(i.ToString(), "SEK", i + 1, i)).ToArray();
        var result = FinanceReportProvider.AttachCharts(Report("payables_aging", Section("obligations", rows)));
        Assert.Empty(result.Charts!);
        Assert.Equal(201, result.Sections.Single().Rows.Count);
        Assert.Contains(result.Warnings, w => w.Message.Contains("complete chart exceeds"));
    }

    [Fact]
    public void Budget_groups_actual_and_budget_without_combining_currencies()
    {
        ReportRow Budget(string key, string currency) => new(key, new Dictionary<string, ReportCell>
        {
            ["month"] = new(Text: "2026-01"), ["account"] = new(Text: key), ["cost_center"] = new(Text: "Office"),
            ["actual"] = new(Number: 80, Currency: currency), ["budget"] = new(Number: 100, Currency: currency)
        });
        var result = FinanceReportProvider.AttachCharts(Report("budget_variance", Section("variance", Budget("a", "SEK"), Budget("b", "EUR"))));
        Assert.Equal(2, result.Charts!.Count);
        Assert.All(result.Charts, c => { Assert.Equal(2, c.Series.Count); Assert.Equal(ChartStacking.None, c.Stacking); });
        AssertCellParity(result);
    }

    [Fact]
    public void Cash_bridge_reverses_outflows_explicitly_and_preserves_negative_closing_cash()
    {
        var row = new ReportRow("SEK", new Dictionary<string, ReportCell>
        {
            ["starting_cash"] = new(Number: 50, Currency: "SEK"), ["inflows"] = new(Number: 20, Currency: "SEK"),
            ["outflows"] = new(Number: 100, Currency: "SEK"), ["projected_cash"] = new(Number: -30, Currency: "SEK")
        });
        var result = FinanceReportProvider.AttachCharts(Report("liquidity_forecast", Section("forecast", row)));
        var points = result.Charts!.Single().Series.Single().Points;
        Assert.Equal(-1, points[2].ValueSource!.Multiplier);
        Assert.Equal(-100m, points[2].Value);
        Assert.Equal(-30m, points[^1].Value);
        AssertCellParity(result);
    }

    [Fact]
    public void Empty_or_blocked_statement_evidence_never_creates_chart_claims()
    {
        var empty = FinanceReportProvider.AttachCharts(Profit(0, 0, 0) with { Warnings = [new("statement_empty", "No source accounts")] });
        Assert.Empty(empty.Charts!);
        Assert.Contains(empty.Warnings, w => w.Code == "chart_evidence_missing");
        var blocked = FinanceReportProvider.AttachCharts(Profit(100, -30, 70) with { Blockers = [new("statement_unclassified", "Missing mapping")] });
        Assert.Empty(blocked.Charts!);
        var missing = FinanceReportProvider.AttachCharts(Report("profit_loss", Section("statement", MoneyRow("revenue", null))));
        Assert.Empty(missing.Charts!);
        Assert.Contains(missing.Warnings, w => w.Code == "chart_unavailable");
    }

    [Fact]
    public void Mismatched_comparison_currency_is_not_plotted_as_the_current_currency()
    {
        var row = MoneyRow("revenue", 100) with { Cells = new Dictionary<string, ReportCell>
        { ["label"] = new(Text: "Revenue"), ["amount"] = new(Number: 100, Currency: "SEK"), ["comparison"] = new(Number: 10, Currency: "EUR") } };
        var result = FinanceReportProvider.AttachCharts(Report("profit_loss", Section("statement", row)));
        Assert.Empty(result.Charts!);
        Assert.Contains(result.Warnings, w => w.Message.Contains("currencies do not match"));
    }

    [Fact]
    public void Missing_scatter_days_do_not_become_zero_coordinates()
    {
        var row = Obligation("a", "SEK", 50, 5);
        row = row with { Cells = new Dictionary<string, ReportCell>(row.Cells) { ["days"] = new() } };
        var result = FinanceReportProvider.AttachCharts(Report("receivables_aging", Section("obligations", row)));
        Assert.Empty(result.Charts!);
        Assert.Contains(result.Warnings, w => w.Message.Contains("source days overdue are missing"));
    }

    [Fact]
    public void Chart_precision_limit_preserves_exact_table_amounts()
    {
        var result = FinanceReportProvider.AttachCharts(Profit(1000000000000001m, 0, 1000000000000001m));
        Assert.Empty(result.Charts!);
        Assert.Equal(1000000000000001m, result.Sections.Single().Rows.Single(r => r.Key == "net").Cells["amount"].Number);
        Assert.Contains(result.Warnings, w => w.Message.Contains("chart precision limit"));
    }

    [Fact]
    public void Kpi_charts_separate_currencies_percentages_and_ratios_and_keep_unavailable_margins()
    {
        ReportRow Metric(string key, decimal? amount, string unit, string? currency = null) => new(key, new Dictionary<string, ReportCell>
        {
            ["label"] = new(Text: key), ["value"] = new(Number: amount, Currency: currency), ["unit"] = new(Text: unit),
            ["comparison"] = new()
        });
        var result = FinanceReportProvider.AttachCharts(Report("kpis", Section("metrics",
            Metric("net_profit", 30, "SEK", "SEK"), Metric("net_margin", 10, "percent"),
            Metric("gross_margin", null, "percent"), Metric("current_ratio", 1.5m, "ratio"))));
        Assert.Equal(3, result.Charts!.Count);
        Assert.Single(result.Charts, c => c.Currency == "SEK" && c.Unit == "currency");
        var percentages = Assert.Single(result.Charts, c => c.Unit == "percent");
        Assert.Null(percentages.Series.Single().Points.Single(p => p.Key == "gross_margin").Value);
        Assert.Single(result.Charts, c => c.Unit == "ratio" && c.Currency is null);
        AssertCellParity(result);
    }

    private static ReportResult Profit(decimal revenue, decimal cost, decimal net) => Report("profit_loss", Section("statement",
        MoneyRow("sales", revenue), MoneyRow("revenue", revenue), MoneyRow("cost_of_sales", cost),
        MoneyRow("external", 0), MoneyRow("staff", 0), MoneyRow("depreciation", 0), MoneyRow("operating", revenue + cost),
        MoneyRow("financial_income", 0), MoneyRow("financial_expense", 0), MoneyRow("before_tax", revenue + cost), MoneyRow("tax", 0), MoneyRow("net", net)));
    private static ReportResult Report(string key, params ReportSection[] sections) => new("finance." + key, key,
        new(2026, 11, 12, 0, 0, 0, DateTimeKind.Utc), "test_recorded_cells", "1", new(new Dictionary<string, string>()), sections, [], [], [], null);
    private static ReportSection Section(string key, params ReportRow[] rows) => new(key, key,
        rows.SelectMany(r => r.Cells.Keys).Distinct().Select(c => new ReportColumn(c, c)).ToArray(), rows);
    private static ReportRow MoneyRow(string key, decimal? value) => new(key, new Dictionary<string, ReportCell>
        { ["label"] = new(Text: key), ["amount"] = new(Number: value, Currency: "SEK"), ["comparison"] = new(Currency: "SEK") });
    private static ReportRow AgingRow(string key, string currency, string bucket, decimal value) => new(key, new Dictionary<string, ReportCell>
        { ["currency"] = new(Text: currency), ["bucket"] = new(Text: bucket), ["amount"] = new(Number: value, Currency: currency) });
    private static ReportRow Obligation(string key, string currency, decimal value, decimal days) => new(key, new Dictionary<string, ReportCell>
        { ["number"] = new(Text: key), ["amount"] = new(Number: value, Currency: currency), ["days"] = new(Number: days) });
    private static void AssertCellParity(ReportResult result)
    {
        foreach (var chart in result.Charts!)
        foreach (var point in chart.Series.SelectMany(s => s.Points))
        {
            var source = Assert.IsType<ChartValueReference>(point.ValueSource);
            var cell = result.Sections.Single(s => s.Key == source.SectionKey).Rows.Single(r => r.Key == source.RowKey).Cells[source.ColumnKey];
            Assert.Equal(cell.Number * source.Multiplier, point.Value);
            Assert.Equal(cell.Currency, chart.Currency);
            if (chart.Kind != ChartKinds.Scatter) continue;
            var xSource = Assert.IsType<ChartValueReference>(point.XSource);
            var xCell = result.Sections.Single(s => s.Key == xSource.SectionKey).Rows.Single(r => r.Key == xSource.RowKey).Cells[xSource.ColumnKey];
            Assert.Equal(xCell.Number * xSource.Multiplier, point.X);
        }
    }
}
