using VirtualCompany.Application.Reporting;
using VirtualCompany.Shared;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class FinanceReportProvider
{
    private async Task<ReportResult> StatementAsync(Guid company, string kind, ReportParameters parameters, CancellationToken ct)
    {
        var period = Id(parameters, "fiscalPeriodId");
        var comparison = OptionalId(parameters, "comparisonFiscalPeriodId");
        var report = await statements.GetAsync(new(company, period, kind == "balance_sheet" ? "balance-sheet" : "profit-loss", comparison,
            OptionalId(parameters, "snapshotId"), OptionalId(parameters, "comparisonSnapshotId")), ct);
        var sources = report.Rows.SelectMany(x => x.Accounts).DistinctBy(x => x.Code)
            .Select(x => new ReportSource("account", x.AccountId?.ToString() ?? x.Code, x.Code + " " + x.Name,
                $"/finance/accounting/reports?companyId={company:D}&periodId={period:D}&view=ledger&accountId={x.AccountId:D}")).ToList();
        if (report.Snapshot is { } snapshot) sources.Add(new("statement_snapshot", snapshot.Id.ToString(), snapshot.Checksum));
        var warnings = report.Warnings.Select(x => new ReportIssue("statement_warning", x)).ToList();
        var blockers = new List<ReportIssue>();
        if (report.Rows.Any(x => x.Key == "unclassified")) blockers.Add(new("statement_unclassified", "Classify the unmapped statement accounts before retaining this report."));
        if (report.BalanceDifference is not null and not 0m) blockers.Add(new("balance_sheet_difference", "Assets and equity plus liabilities do not reconcile."));
        if (!report.Rows.SelectMany(x => x.Accounts).Any()) warnings.Add(new("statement_empty", "No contributing accounts were returned for this statement scope."));
        var sections = new List<ReportSection>();
        if (kind is "profit_loss" or "balance_sheet")
        {
            sections.Add(Table("statement", report.PeriodName,
                [new("label", "Line"), new("amount", "Amount", "money"), new("comparison", "Comparison", "money"), new("change", "Change %", "percent")],
                report.Rows.Where(x => x.Kind != "heading").Select(x => Row(x.Key,
                    ("label", Text(x.LabelEn)), ("amount", Amount(x.Amount, report.Currency)),
                    ("comparison", Amount(x.ComparisonAmount, report.Currency)), ("change", Amount(x.ChangePercent))))));
            sections.Add(AccountSection(report));
        }
        else if (kind == "cost_analysis")
        {
            var groups = report.Rows.Where(x => x.Key is "cost_of_sales" or "external" or "staff" or "depreciation" or "financial_expense" or "tax").ToArray();
            sections.Add(Table("costs", "Expenses by statement group",
                [new("label", "Group"), new("amount", "Cost", "money"), new("comparison", "Comparison cost", "money"), new("difference", "Cost change", "money")],
                groups.Select(x => Row(x.Key, ("label", Text(x.LabelEn)), ("amount", Amount(-x.Amount, report.Currency)),
                    ("comparison", Amount(-x.ComparisonAmount, report.Currency)), ("difference", Amount(x.ComparisonAmount - x.Amount, report.Currency))))));
            sections.Add(Table("cost_accounts", "Contributing expense accounts",
                [new("group", "Group"), new("account", "Account"), new("amount", "Cost", "money"), new("comparison", "Comparison cost", "money")],
                groups.SelectMany(g => g.Accounts.Select(a => Row(g.Key + ":" + a.Code,
                    ("group", Text(g.LabelEn)), ("account", Text(a.Code + " " + a.Name)), ("amount", Amount(-a.Amount, a.Currency)),
                    ("comparison", Amount(-a.ComparisonAmount, a.Currency)))))));
            warnings.Add(new("company_cost_scope", "Company-level account costs use statement display signs reversed so expenses are positive. Reversals remain negative. Customer and product allocation is unavailable in this report."));
        }
        else
        {
            var ratios = ProfitabilityRows(report).ToList();
            var previous = report.ComparisonPeriodId.HasValue ? ProfitabilityRows(Comparison(report)).ToList() : [];
            if (!report.Rows.SelectMany(x => x.Accounts).Any())
            {
                ratios = ratios.Select(x => x with { Cells = new Dictionary<string, ReportCell>(x.Cells) { ["value"] = Amount(null, x.Cells["value"].Currency) } }).ToList();
                blockers.Add(new("profitability_evidence_missing", "Contributing profit and loss accounts are required to calculate profitability measures."));
            }
            object native = report;
            if (kind == "kpis")
            {
                var balance = await statements.GetAsync(new(company, period, "balance-sheet", comparison), ct);
                sources.AddRange(balance.Rows.SelectMany(x => x.Accounts).DistinctBy(x => x.Code).Select(x =>
                    new ReportSource("account", x.AccountId?.ToString() ?? x.Code, x.Code + " " + x.Name,
                        $"/finance/accounting/reports?companyId={company:D}&periodId={period:D}&view=ledger&accountId={x.AccountId:D}")));
                if (balance.Snapshot is { } balanceSnapshot) sources.Add(new("statement_snapshot", balanceSnapshot.Id.ToString(), balanceSnapshot.Checksum));
                if (balance.Currency != report.Currency) throw new ReportingException("report_currency_mismatch", "Profit and loss and balance sheet currencies must match.");
                var currentAssets = Sum(balance, "inventory", "receivables", "cash", "other_assets");
                var currentDebt = Sum(balance, "payables", "short_debt");
                ratios.Add(Metric("working_capital", "Working capital", currentAssets - currentDebt, "currency", report.Currency, "Current assets minus current liabilities"));
                ratios.Add(Metric("current_ratio", "Current ratio", Ratio(currentAssets, currentDebt), "ratio", null, "Current assets divided by positive current liabilities"));
                ratios.Add(Metric("equity_ratio", "Equity ratio", Ratio(Sum(balance, "equity"), Sum(balance, "assets"), 100), "percent", null, "Equity divided by positive total assets × 100"));
                if (balance.ComparisonPeriodId.HasValue)
                {
                    var priorBalance = Comparison(balance);
                    var priorAssets = Sum(priorBalance, "inventory", "receivables", "cash", "other_assets");
                    var priorDebt = Sum(priorBalance, "payables", "short_debt");
                    previous.Add(Metric("working_capital", "Working capital", priorAssets - priorDebt, "currency", balance.Currency, ""));
                    previous.Add(Metric("current_ratio", "Current ratio", Ratio(priorAssets, priorDebt), "ratio", null, ""));
                    previous.Add(Metric("equity_ratio", "Equity ratio", Ratio(Sum(priorBalance, "equity"), Sum(priorBalance, "assets"), 100), "percent", null, ""));
                }
                if (balance.BalanceDifference is not null and not 0m) blockers.Add(new("balance_sheet_difference", "Balance-sheet inputs do not reconcile."));
                if (balance.Rows.Any(x => x.Key == "unclassified")) blockers.Add(new("balance_sheet_unclassified", "Classify all balance-sheet accounts before calculating balance-sheet KPIs."));
                if (!balance.Rows.SelectMany(x => x.Accounts).Any())
                {
                    blockers.Add(new("balance_evidence_missing", "Contributing balance-sheet accounts are required to calculate balance-sheet KPIs."));
                    ratios = ratios.Select(x => x.Key is "working_capital" or "current_ratio" or "equity_ratio"
                        ? x with { Cells = new Dictionary<string, ReportCell>(x.Cells) { ["value"] = Amount(null, x.Cells["value"].Currency) } } : x).ToList();
                }
                warnings.AddRange(balance.Warnings.Select(x => new ReportIssue("balance_warning", x)));
                native = new { ProfitAndLoss = report, BalanceSheet = balance };
            }
            sections.Add(Table("metrics", kind == "kpis" ? "Financial KPIs" : "Company profitability",
                [new("label", "Measure"), new("value", "Value", "number"), new("comparison", "Comparison", "number"), new("unit", "Unit"), new("formula", "Calculation")],
                ratios.Select(row => row with { Cells = new Dictionary<string, ReportCell>(row.Cells)
                {
                    ["comparison"] = previous.FirstOrDefault(x => x.Key == row.Key)?.Cells["value"] ?? Amount(null)
                } })));
            warnings.Add(new("ratio_definition", "Margins require positive operating income. Ratios with zero or negative denominators are unavailable. Profitability is measured for the company and selected fiscal period."));
            return Result(kind, parameters, report.SourceMode, "finance-management-ratios/1.0", sections, native, sources, warnings, blockers);
        }
        return Result(kind, parameters, report.SourceMode, report.LayoutVersion, sections, report, sources, warnings, blockers);
    }

    private static ReportSection AccountSection(StatementWorkspaceReport report) => Table("accounts", "Contributing accounts",
        [new("group", "Statement group"), new("account", "Account"), new("amount", "Amount", "money"), new("comparison", "Comparison", "money")],
        report.Rows.Where(x => x.Kind == "detail").SelectMany(g => g.Accounts.Select(a => Row(g.Key + ":" + a.Code,
            ("group", Text(g.LabelEn)), ("account", Text(a.Code + " " + a.Name)), ("amount", Amount(a.Amount, a.Currency)), ("comparison", Amount(a.ComparisonAmount, a.Currency))))));

    private static decimal Sum(StatementWorkspaceReport report, params string[] keys) => report.Rows.Where(x => keys.Contains(x.Key)).Sum(x => x.Amount);
    private static StatementWorkspaceReport Comparison(StatementWorkspaceReport report) => report with
    {
        Rows = report.Rows.Select(x => x with { Amount = x.ComparisonAmount ?? 0m }).ToArray()
    };
    internal static decimal? Ratio(decimal numerator, decimal denominator, decimal scale = 1m) =>
        denominator > 0m ? decimal.Round(numerator / denominator * scale, 4, MidpointRounding.ToEven) : null;
    private static ReportRow Metric(string key, string label, decimal? value, string unit, string? currency, string formula) =>
        Row(key, ("label", Text(label)), ("value", Amount(value, currency)), ("unit", Text(currency ?? unit)), ("formula", Text(formula)));
    private static IEnumerable<ReportRow> ProfitabilityRows(StatementWorkspaceReport report)
    {
        var revenue = Sum(report, "revenue");
        var gross = revenue + Sum(report, "cost_of_sales");
        var operatingProfit = Sum(report, "operating");
        var net = Sum(report, "net");
        return [Metric("revenue", "Operating income", revenue, "currency", report.Currency, "Authoritative statement operating income"),
            Metric("gross_profit", "Gross profit", gross, "currency", report.Currency, "Operating income plus signed cost of sales"),
            Metric("operating_profit", "Operating profit", operatingProfit, "currency", report.Currency, "Authoritative statement operating profit"),
            Metric("net_profit", "Net profit", net, "currency", report.Currency, "Authoritative statement period profit"),
            Metric("gross_margin", "Gross margin", Ratio(gross, revenue, 100), "percent", null, "Gross profit divided by positive operating income × 100"),
            Metric("operating_margin", "Operating margin", Ratio(operatingProfit, revenue, 100), "percent", null, "Operating profit divided by positive operating income × 100"),
            Metric("net_margin", "Net margin", Ratio(net, revenue, 100), "percent", null, "Net profit divided by positive operating income × 100")];
    }
}
