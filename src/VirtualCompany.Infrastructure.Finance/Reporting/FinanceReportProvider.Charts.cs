using VirtualCompany.Infrastructure.Finance.Reporting;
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
            return report with { Charts = [], Warnings = [.. warnings, new("chart_evidence_missing", ReportText.Get("ChartsRequireContributingAccountEvidenceTheStatementTableRemains"))] };

        void Unavailable(string reason) => warnings.Add(new("chart_unavailable", reason));
        void Add(ChartDefinition chart)
        {
            if (charts.Count >= 12 || chart.Series.Count > 8 || chart.Series.Any(s => s.Points.Count > 200))
            { Unavailable(string.Format(ReportText.Get("Text0TheCompleteChartExceedsTheDisplayLimitAll"), chart.Title)); return; }
            if (chart.Series.Count == 0 || !chart.Series.SelectMany(s => s.Points).Any(p => p.Value.HasValue)) return;
            if (chart.Series.SelectMany(s => s.Points).Any(p => p.Value is < -1000000000000000m or > 1000000000000000m || p.X is < -1000000000000000m or > 1000000000000000m))
            { Unavailable(string.Format(ReportText.Get("Text0AmountsExceedTheChartPrecisionLimitUseThe"), chart.Title)); return; }
            if (chart.Kind == ChartKinds.Scatter && chart.Series.SelectMany(s => s.Points).Any(p => p.X is null))
            { Unavailable(string.Format(ReportText.Get("Text0SourceDaysOverdueAreMissingNoSubstituteCoordinates"), chart.Title)); return; }
            if (chart.Kind == ChartKinds.Waterfall)
            {
                decimal running = 0;
                foreach (var point in chart.Series[0].Points)
                {
                    running = point.IsTotal ? point.Value!.Value : running + point.Value!.Value;
                    if (running is < -1000000000000000m or > 1000000000000000m)
                    { Unavailable(string.Format(ReportText.Get("Text0CumulativeAmountsExceedTheChartPrecisionLimitUse"), chart.Title)); return; }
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
                { Unavailable(string.Format(ReportText.Get("Text0CurrentAndComparisonCurrenciesDoNotMatch"), title)); continue; }
                var series = new List<ChartSeries> { new(valueColumn, valueColumn == "actual" ? ReportText.Get("Actual") : ReportText.Get("Current"), points.Select(r => Point(section, r, valueColumn)).ToArray()) };
                if (points.Any(r => Cell(r, comparisonColumn).Number.HasValue))
                    series.Add(new(comparisonColumn, comparisonColumn == "budget" ? ReportText.Get("Budget") : ReportText.Get("Comparison"), points.Select(r => Point(section, r, comparisonColumn)).ToArray()));
                Add(new(key + CurrencyKey(currency), WithCurrency(title, currency), ChartKinds.Bar, series,
                    YAxisLabel: currency ?? unit, Unit: currency is null ? unit : "currency", Currency: currency));
            }
        }

        var statement = report.Sections.FirstOrDefault(x => x.Key == "statement");
        if (report.ReportKey == "finance.profit_loss" && statement is not null)
        {
            Bars(statement, statement.Rows.Where(r => r.Key is "revenue" or "operating" or "net").ToArray(), "performance", ReportText.Get("IncomeAndProfit"));
            string[] keys = ["revenue", "cost_of_sales", "external", "staff", "depreciation", "financial_income", "financial_expense", "tax", "net"];
            var rows = keys.Select(k => statement.Rows.FirstOrDefault(r => r.Key == k)).ToArray();
            if (rows.Any(r => r is null || Cell(r, "amount").Number is null))
                Unavailable(ReportText.Get("ProfitBridgeRequiresAllStatementGroupsAndThePeriod"));
            else
            {
                var complete = rows.Select(r => r!).ToArray();
                var currencies = complete.Select(r => Cell(r, "amount").Currency).Distinct().ToArray();
                var amounts = complete.Select(r => Cell(r, "amount").Number!.Value).ToArray();
                if (currencies.Length != 1 || amounts.Take(amounts.Length - 1).Sum() != amounts[^1])
                    Unavailable(ReportText.Get("ProfitBridgeIsUnavailableBecauseItsSignedGroupsDo"));
                else Add(new("profit_bridge", WithCurrency(ReportText.Get("OperatingIncomeToPeriodProfit"), currencies[0]), ChartKinds.Waterfall,
                    [new("profit", ReportText.Get("SignedStatementAmounts"), complete.Select((r, i) => Point(statement, r, "amount") with { IsTotal = i == 0 || i == complete.Length - 1 }).ToArray())],
                    YAxisLabel: currencies[0], Unit: "currency", Currency: currencies[0],
                    Description: ReportText.Get("OperatingIncomeIsTheOpening")));
            }
        }
        else if (report.ReportKey == "finance.balance_sheet" && statement is not null)
            Bars(statement, statement.Rows.Where(r => r.Key is "assets" or "equity" or "debt").ToArray(), "financial_position", ReportText.Get("AssetsEquityAndLiabilities"));
        else if (report.ReportKey == "finance.cost_analysis" && report.Sections.FirstOrDefault(x => x.Key == "costs") is { } costs)
        {
            Bars(costs, costs.Rows, "cost_comparison", ReportText.Get("ExpensesByStatementGroup"));
            foreach (var group in costs.Rows.GroupBy(r => Cell(r, "amount").Currency, StringComparer.Ordinal))
            {
                if (group.Any(r => Cell(r, "amount").Number is null or < 0m))
                { Unavailable(ReportText.Get("ExpenseShareRequiresCompleteNonnegativeCostsSignedReversalsRemain")); continue; }
                if (!group.Any(r => Cell(r, "amount").Number > 0m)) continue;
                Add(new("expense_share" + CurrencyKey(group.Key), WithCurrency(ReportText.Get("ExpenseShareByStatementGroup"), group.Key), ChartKinds.Pie,
                    [new("costs", ReportText.Get("Expenses"), group.Select(r => Point(costs, r, "amount")).ToArray())], Unit: "currency", Currency: group.Key));
            }
        }
        else if (report.ReportKey is "finance.profitability" or "finance.kpis" && report.Sections.FirstOrDefault(x => x.Key == "metrics") is { } metrics)
        {
            Bars(metrics, metrics.Rows.Where(r => Cell(r, "value").Currency is not null).ToArray(), "profitability", ReportText.Get("CompanyFinancialMeasures"), "value");
            Bars(metrics, metrics.Rows.Where(r => Cell(r, "unit").Text == "percent").ToArray(), "margins", ReportText.Get("FinancialPercentages"), "value", unit: "percent");
            Bars(metrics, metrics.Rows.Where(r => Cell(r, "unit").Text == "ratio").ToArray(), "ratios", ReportText.Get("FinancialRatios"), "value", unit: "ratio");
        }
        else if (report.ReportKey == "finance.budget_variance" && report.Sections.FirstOrDefault(x => x.Key == "variance") is { } variance)
            Bars(variance, variance.Rows, "budget_actual", ReportText.Get("BudgetVersusActualByMonthAccountAndCostCenter"), "actual", "budget");
        else if (report.ReportKey is "finance.receivables_aging" or "finance.payables_aging")
        {
            if (report.Sections.FirstOrDefault(x => x.Key == "aging_summary") is { } aging)
            {
                foreach (var group in aging.Rows.GroupBy(r => Cell(r, "amount").Currency, StringComparer.Ordinal))
                {
                    Add(new("aging_buckets" + CurrencyKey(group.Key), WithCurrency(ReportText.Get("OpenObligationsByAgingBucket"), group.Key), ChartKinds.Bar,
                        group.Select(r => new ChartSeries(r.Key, Label(r), [Point(aging, r, "amount") with { Key = "open", Label = ReportText.Get("OpenObligations") }])).ToArray(),
                        YAxisLabel: group.Key, Unit: "currency", Currency: group.Key, Stacking: ChartStacking.Normal,
                        Description: ReportText.Get("EachStackIsARecordedAgingBucketCurrencyTotals")));
                }
            }
            if (report.Sections.FirstOrDefault(x => x.Key == "obligations") is { } obligations)
            {
                foreach (var group in obligations.Rows.GroupBy(r => Cell(r, "amount").Currency, StringComparer.Ordinal))
                    Add(new("obligation_scatter" + CurrencyKey(group.Key), WithCurrency(ReportText.Get("OpenAmountAndDaysOverdue"), group.Key), ChartKinds.Scatter,
                        [new("obligations", ReportText.Get("SourceObligations"), group.Select(r => Point(obligations, r, "amount") with
                        { X = Cell(r, "days").Number, XSource = new(obligations.Key, r.Key, "days") }).ToArray())],
                        XAxisLabel: ReportText.Get("DaysOverdue"), YAxisLabel: group.Key, Unit: "currency", Currency: group.Key,
                        Description: ReportText.Get("OnePointPerSourceObligationUsingTheRecordedDays")));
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
                { Unavailable(string.Format(ReportText.Get("CashOutlookFor0CompleteReconciledCashAndObligation"), currency)); continue; }
                var labels = new[] { ReportText.Get("StartingCash"), ReportText.Get("ExpectedInflows"), ReportText.Get("ExpectedOutflows"), ReportText.Get("ProjectedCash") };
                Add(new("cash_bridge" + CurrencyKey(currency), WithCurrency(forecast.Title, currency), ChartKinds.Waterfall,
                    [new("cash", ReportText.Get("CashOutlook"), columns.Select((c, i) => Point(forecast, row, c, i == 2 ? -1 : 1) with
                    { Key = c, Label = labels[i], IsTotal = i == 0 || i == 3 }).ToArray())],
                    YAxisLabel: currency, Unit: "currency", Currency: currency,
                    Description: ReportText.Get("RecordedStartingCashPlusExpectedInflowsLessExpectedOutflows")));
            }
        }
        if (charts.Count == 0 && !warnings.Any(x => x.Code == "chart_unavailable"))
            Unavailable(ReportText.Get("NoSupportedChartValuesAreAvailableForThisReport"));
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
            "current" => ReportText.Get("NotOverdue"), "past_due_1_30" => ReportText.Get("Text130DaysOverdue"), "past_due_31_60" => ReportText.Get("Text3160DaysOverdue"),
            "past_due_61_90" => ReportText.Get("Text6190DaysOverdue"), "past_due_over_90" => ReportText.Get("Over90DaysOverdue"), "overdue" => ReportText.Get("Overdue"),
            var value => value
        };
        var label = Cell(row, "label").Text ?? bucket ?? Cell(row, "number").Text;
        label ??= string.Join(" · ", new[] { Cell(row, "month").Text, Cell(row, "account").Text, Cell(row, "cost_center").Text }.Where(x => !string.IsNullOrEmpty(x)));
        return ShortLabel(string.IsNullOrEmpty(label) ? row.Key : label);
    }
    private static ChartPoint Point(ReportSection section, ReportRow row, string column, int multiplier = 1) =>
        new(row.Key, Label(row), Cell(row, column).Number * multiplier, ValueSource: new(section.Key, row.Key, column, multiplier));
}
