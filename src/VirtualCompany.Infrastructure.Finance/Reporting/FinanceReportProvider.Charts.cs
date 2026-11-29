using VirtualCompany.Shared.Charts;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class FinanceReportProvider
{
    // Chart coordinates are projections of retained cells, never a second accounting calculation.
    internal static ReportResult AttachCharts(ReportResult report)
    {
        if (report.Blockers.Count != 0) return report with { Charts = [] };
        var charts = new List<ChartDefinition>();
        var warnings = report.Warnings.ToList();
        var supported = report.ReportKey is "finance.profit_loss" or "finance.balance_sheet" or "finance.cost_analysis"
            or "finance.profitability" or "finance.kpis" or "finance.budget_variance" or "finance.receivables_aging"
            or "finance.payables_aging" or "finance.liquidity_forecast";
        if (!supported) return report with { Charts = [] };
        if (report.Warnings.Any(x => x.Code == "statement_empty"))
            return report with { Charts = [], Warnings = [.. warnings, new("chart_evidence_missing", "Charts require contributing account evidence; the statement table remains available.")] };

        void Unavailable(string reason) => warnings.Add(new("chart_unavailable", reason));
        void Add(ChartDefinition chart)
        {
            if (charts.Count >= 12 || chart.Series.Count > 8 || chart.Series.Any(s => s.Points.Count > 200))
            { Unavailable($"{chart.Title}: the complete chart exceeds the display limit. All source rows remain in the tables."); return; }
            if (chart.Series.Count == 0 || !chart.Series.SelectMany(s => s.Points).Any(p => p.Value.HasValue)) return;
            if (chart.Series.SelectMany(s => s.Points).Any(p => p.Value is < -1000000000000000m or > 1000000000000000m || p.X is < -1000000000000000m or > 1000000000000000m))
            { Unavailable($"{chart.Title}: amounts exceed the chart precision limit. Use the exact table values."); return; }
            if (chart.Kind == ChartKinds.Scatter && chart.Series.SelectMany(s => s.Points).Any(p => p.X is null))
            { Unavailable($"{chart.Title}: source days overdue are missing. No substitute coordinates were plotted."); return; }
            if (chart.Kind == ChartKinds.Waterfall)
            {
                decimal running = 0;
                foreach (var point in chart.Series[0].Points)
                {
                    running = point.IsTotal ? point.Value!.Value : running + point.Value!.Value;
                    if (running is < -1000000000000000m or > 1000000000000000m)
                    { Unavailable($"{chart.Title}: cumulative amounts exceed the chart precision limit. Use the exact table values."); return; }
                }
            }
            charts.Add(chart);
        }
        void Bars(ReportSection section, IReadOnlyList<ReportRow> rows, string key, string title,
            string valueColumn = "amount", string comparisonColumn = "comparison", string? unit = null)
        {
            foreach (var group in rows.GroupBy(r => Cell(r, valueColumn).Currency, StringComparer.Ordinal))
            {
                var currency = group.Key;
                var points = group.ToArray();
                if (points.Any(r => Cell(r, comparisonColumn).Number.HasValue && Cell(r, comparisonColumn).Currency != currency))
                { Unavailable($"{title}: current and comparison currencies do not match."); continue; }
                var series = new List<ChartSeries> { new(valueColumn, valueColumn == "actual" ? "Actual" : "Current", points.Select(r => Point(section, r, valueColumn)).ToArray()) };
                if (points.Any(r => Cell(r, comparisonColumn).Number.HasValue))
                    series.Add(new(comparisonColumn, comparisonColumn == "budget" ? "Budget" : "Comparison", points.Select(r => Point(section, r, comparisonColumn)).ToArray()));
                Add(new(key + CurrencyKey(currency), WithCurrency(title, currency), ChartKinds.Bar, series,
                    YAxisLabel: currency ?? unit, Unit: currency is null ? unit : "currency", Currency: currency));
            }
        }

        var statement = report.Sections.FirstOrDefault(x => x.Key == "statement");
        if (report.ReportKey == "finance.profit_loss" && statement is not null)
        {
            Bars(statement, statement.Rows.Where(r => r.Key is "revenue" or "operating" or "net").ToArray(), "performance", "Income and profit");
            string[] keys = ["revenue", "cost_of_sales", "external", "staff", "depreciation", "financial_income", "financial_expense", "tax", "net"];
            var rows = keys.Select(k => statement.Rows.FirstOrDefault(r => r.Key == k)).ToArray();
            if (rows.Any(r => r is null || Cell(r, "amount").Number is null))
                Unavailable("Profit bridge requires all statement groups and the period profit total.");
            else
            {
                var complete = rows.Select(r => r!).ToArray();
                var currencies = complete.Select(r => Cell(r, "amount").Currency).Distinct().ToArray();
                var amounts = complete.Select(r => Cell(r, "amount").Number!.Value).ToArray();
                if (currencies.Length != 1 || amounts.Take(amounts.Length - 1).Sum() != amounts[^1])
                    Unavailable("Profit bridge is unavailable because its signed groups do not reconcile to period profit in one currency.");
                else Add(new("profit_bridge", WithCurrency("Operating income to period profit", currencies[0]), ChartKinds.Waterfall,
                    [new("profit", "Signed statement amounts", complete.Select((r, i) => Point(statement, r, "amount") with { IsTotal = i == 0 || i == complete.Length - 1 }).ToArray())],
                    YAxisLabel: currencies[0], Unit: "currency", Currency: currencies[0],
                    Description: "Operating income is the opening total. Signed expense and financial groups bridge to the retained period profit total; intermediate statement subtotals are excluded."));
            }
        }
        else if (report.ReportKey == "finance.balance_sheet" && statement is not null)
            Bars(statement, statement.Rows.Where(r => r.Key is "assets" or "equity" or "debt").ToArray(), "financial_position", "Assets, equity and liabilities");
        else if (report.ReportKey == "finance.cost_analysis" && report.Sections.FirstOrDefault(x => x.Key == "costs") is { } costs)
        {
            Bars(costs, costs.Rows, "cost_comparison", "Expenses by statement group");
            foreach (var group in costs.Rows.GroupBy(r => Cell(r, "amount").Currency, StringComparer.Ordinal))
            {
                if (group.Any(r => Cell(r, "amount").Number is null or < 0m))
                { Unavailable("Expense share requires complete nonnegative costs. Signed reversals remain visible in the expense bar chart and table."); continue; }
                if (!group.Any(r => Cell(r, "amount").Number > 0m)) continue;
                Add(new("expense_share" + CurrencyKey(group.Key), WithCurrency("Expense share by statement group", group.Key), ChartKinds.Pie,
                    [new("costs", "Expenses", group.Select(r => Point(costs, r, "amount")).ToArray())], Unit: "currency", Currency: group.Key));
            }
        }
        else if (report.ReportKey is "finance.profitability" or "finance.kpis" && report.Sections.FirstOrDefault(x => x.Key == "metrics") is { } metrics)
        {
            Bars(metrics, metrics.Rows.Where(r => Cell(r, "value").Currency is not null).ToArray(), "profitability", "Company financial measures", "value");
            Bars(metrics, metrics.Rows.Where(r => Cell(r, "unit").Text == "percent").ToArray(), "margins", "Financial percentages", "value", unit: "percent");
            Bars(metrics, metrics.Rows.Where(r => Cell(r, "unit").Text == "ratio").ToArray(), "ratios", "Financial ratios", "value", unit: "ratio");
        }
        else if (report.ReportKey == "finance.budget_variance" && report.Sections.FirstOrDefault(x => x.Key == "variance") is { } variance)
            Bars(variance, variance.Rows, "budget_actual", "Budget versus actual by month, account and cost center", "actual", "budget");
        else if (report.ReportKey is "finance.receivables_aging" or "finance.payables_aging")
        {
            if (report.Sections.FirstOrDefault(x => x.Key == "aging_summary") is { } aging)
            {
                foreach (var group in aging.Rows.GroupBy(r => Cell(r, "amount").Currency, StringComparer.Ordinal))
                {
                    Add(new("aging_buckets" + CurrencyKey(group.Key), WithCurrency("Open obligations by aging bucket", group.Key), ChartKinds.Bar,
                        group.Select(r => new ChartSeries(r.Key, Label(r), [Point(aging, r, "amount") with { Key = "open", Label = "Open obligations" }])).ToArray(),
                        YAxisLabel: group.Key, Unit: "currency", Currency: group.Key, Stacking: ChartStacking.Normal,
                        Description: "Each stack is a recorded aging bucket. Currency totals are kept separate."));
                }
            }
            if (report.Sections.FirstOrDefault(x => x.Key == "obligations") is { } obligations)
            {
                foreach (var group in obligations.Rows.GroupBy(r => Cell(r, "amount").Currency, StringComparer.Ordinal))
                    Add(new("obligation_scatter" + CurrencyKey(group.Key), WithCurrency("Open amount and days overdue", group.Key), ChartKinds.Scatter,
                        [new("obligations", "Source obligations", group.Select(r => Point(obligations, r, "amount") with
                        { X = Cell(r, "days").Number, XSource = new(obligations.Key, r.Key, "days") }).ToArray())],
                        XAxisLabel: "Days overdue", YAxisLabel: group.Key, Unit: "currency", Currency: group.Key,
                        Description: "One point per source obligation, using the recorded days overdue and remaining amount."));
            }
        }
        else if (report.ReportKey == "finance.liquidity_forecast" && report.Sections.FirstOrDefault(x => x.Key == "forecast") is { } forecast)
        {
            foreach (var row in forecast.Rows)
            {
                var currency = Cell(row, "starting_cash").Currency;
                string[] columns = ["starting_cash", "inflows", "outflows", "projected_cash"];
                var amounts = columns.Select(c => Cell(row, c).Number).ToArray();
                if (amounts.Any(a => a is null) || columns.Any(c => Cell(row, c).Currency != currency) || amounts[0] + amounts[1] - amounts[2] != amounts[3])
                { Unavailable($"Cash outlook for {currency}: complete reconciled cash and obligation evidence is required."); continue; }
                var labels = new[] { "Starting cash", "Expected inflows", "Expected outflows", "Projected cash" };
                Add(new("cash_bridge" + CurrencyKey(currency), WithCurrency(forecast.Title, currency), ChartKinds.Waterfall,
                    [new("cash", "Cash outlook", columns.Select((c, i) => Point(forecast, row, c, i == 2 ? -1 : 1) with
                    { Key = c, Label = labels[i], IsTotal = i == 0 || i == 3 }).ToArray())],
                    YAxisLabel: currency, Unit: "currency", Currency: currency,
                    Description: "Recorded starting cash plus expected inflows less expected outflows equals projected cash at the forecast horizon. This is not a daily minimum forecast."));
            }
        }
        if (charts.Count == 0 && !warnings.Any(x => x.Code == "chart_unavailable"))
            Unavailable("No supported chart values are available for this report scope. Source tables remain available.");
        return report with { Charts = charts, Warnings = warnings };
    }

    private static ReportCell Cell(ReportRow row, string column) => row.Cells.GetValueOrDefault(column) ?? new();
    private static string CurrencyKey(string? currency) => currency is null ? "" : "_" + currency.ToLowerInvariant();
    private static string WithCurrency(string title, string? currency) => ShortLabel(currency is null ? title : title + " · " + currency);
    private static string ShortLabel(string value) => value.Length <= 256 ? value : value[..253] + "...";
    private static string Label(ReportRow row)
    {
        var bucket = Cell(row, "bucket").Text switch
        {
            "current" => "Not overdue", "past_due_1_30" => "1–30 days overdue", "past_due_31_60" => "31–60 days overdue",
            "past_due_61_90" => "61–90 days overdue", "past_due_over_90" => "Over 90 days overdue", "overdue" => "Overdue",
            var value => value
        };
        var label = Cell(row, "label").Text ?? bucket ?? Cell(row, "number").Text;
        label ??= string.Join(" · ", new[] { Cell(row, "month").Text, Cell(row, "account").Text, Cell(row, "cost_center").Text }.Where(x => !string.IsNullOrEmpty(x)));
        return ShortLabel(string.IsNullOrEmpty(label) ? row.Key : label);
    }
    private static ChartPoint Point(ReportSection section, ReportRow row, string column, int multiplier = 1) =>
        new(row.Key, Label(row), Cell(row, column).Number * multiplier, ValueSource: new(section.Key, row.Key, column, multiplier));
}
