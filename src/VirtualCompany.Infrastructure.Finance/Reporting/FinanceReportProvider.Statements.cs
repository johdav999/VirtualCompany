using VirtualCompany.Infrastructure.Finance.Reporting;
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
        if (report.Rows.Any(x => x.Key == "unclassified")) blockers.Add(new("statement_unclassified", ReportText.Get("ClassifyTheUnmappedStatementAccountsBeforeRetainingThisReport")));
        if (report.BalanceDifference is not null and not 0m) blockers.Add(new("balance_sheet_difference", ReportText.Get("AssetsAndEquityPlusLiabilitiesDoNotReconcile")));
        if (!report.Rows.SelectMany(x => x.Accounts).Any()) warnings.Add(new("statement_empty", ReportText.Get("NoContributingAccountsWereReturnedForThisStatementScope")));
        var sections = new List<ReportSection>();
        if (kind is "profit_loss" or "balance_sheet")
        {
            sections.Add(Table("statement", report.PeriodName,
                [new("label", ReportText.Get("Line")), new("amount", ReportText.Get("Amount"), "money"), new("comparison", ReportText.Get("Comparison"), "money"), new("change", ReportText.Get("Change"), "percent")],
                report.Rows.Where(x => x.Kind != "heading").Select(x => Row(x.Key,
                    ("label", Text(StatementRowLabels.Get(x))), ("amount", Amount(x.Amount, report.Currency)),
                    ("comparison", Amount(x.ComparisonAmount, report.Currency)), ("change", Amount(x.ChangePercent))))));
            sections.Add(AccountSection(report));
        }
        else if (kind == "cost_analysis")
        {
            var groups = report.Rows.Where(x => x.Key is "cost_of_sales" or "external" or "staff" or "depreciation" or "financial_expense" or "tax").ToArray();
            sections.Add(Table("costs", ReportText.Get("ExpensesByStatementGroup"),
                [new("label", ReportText.Get("Group")), new("amount", ReportText.Get("Cost"), "money"), new("comparison", ReportText.Get("ComparisonCost"), "money"), new("difference", ReportText.Get("CostChange"), "money")],
                groups.Select(x => Row(x.Key, ("label", Text(StatementRowLabels.Get(x))), ("amount", Amount(-x.Amount, report.Currency)),
                    ("comparison", Amount(-x.ComparisonAmount, report.Currency)), ("difference", Amount(x.ComparisonAmount - x.Amount, report.Currency))))));
            sections.Add(Table("cost_accounts", ReportText.Get("ContributingExpenseAccounts"),
                [new("group", ReportText.Get("Group")), new("account", ReportText.Get("Account")), new("amount", ReportText.Get("Cost"), "money"), new("comparison", ReportText.Get("ComparisonCost"), "money")],
                groups.SelectMany(g => g.Accounts.Select(a => Row(g.Key + ":" + a.Code,
                    ("group", Text(StatementRowLabels.Get(g))), ("account", Text(a.Code + " " + a.Name)), ("amount", Amount(-a.Amount, a.Currency)),
                    ("comparison", Amount(-a.ComparisonAmount, a.Currency)))))));
            warnings.Add(new("company_cost_scope", ReportText.Get("CompanyLevelAccountCostsUse")));
        }
        else
        {
            var ratios = ProfitabilityRows(report).ToList();
            var previous = report.ComparisonPeriodId.HasValue ? ProfitabilityRows(Comparison(report)).ToList() : [];
            if (!report.Rows.SelectMany(x => x.Accounts).Any())
            {
                ratios = ratios.Select(x => x with { Cells = new Dictionary<string, ReportCell>(x.Cells) { ["value"] = Amount(null, x.Cells["value"].Currency) } }).ToList();
                blockers.Add(new("profitability_evidence_missing", ReportText.Get("ContributingProfitAndLossAccountsAreRequiredToCalculate")));
            }
            object native = report;
            if (kind == "kpis")
            {
                var balance = await statements.GetAsync(new(company, period, "balance-sheet", comparison), ct);
                sources.AddRange(balance.Rows.SelectMany(x => x.Accounts).DistinctBy(x => x.Code).Select(x =>
                    new ReportSource("account", x.AccountId?.ToString() ?? x.Code, x.Code + " " + x.Name,
                        $"/finance/accounting/reports?companyId={company:D}&periodId={period:D}&view=ledger&accountId={x.AccountId:D}")));
                if (balance.Snapshot is { } balanceSnapshot) sources.Add(new("statement_snapshot", balanceSnapshot.Id.ToString(), balanceSnapshot.Checksum));
                if (balance.Currency != report.Currency) throw new ReportingException("report_currency_mismatch", ReportText.Get("ProfitAndLossAndBalanceSheetCurrenciesMustMatch"));
                var currentAssets = Sum(balance, "inventory", "receivables", "cash", "other_assets");
                var currentDebt = Sum(balance, "payables", "short_debt");
                ratios.Add(Metric("working_capital", ReportText.Get("WorkingCapital"), currentAssets - currentDebt, "currency", report.Currency, ReportText.Get("CurrentAssetsMinusCurrentLiabilities")));
                ratios.Add(Metric("current_ratio", ReportText.Get("CurrentRatio"), Ratio(currentAssets, currentDebt), "ratio", null, ReportText.Get("CurrentAssetsDividedByPositiveCurrentLiabilities")));
                ratios.Add(Metric("equity_ratio", ReportText.Get("EquityRatio"), Ratio(Sum(balance, "equity"), Sum(balance, "assets"), 100), "percent", null, ReportText.Get("EquityDividedByPositiveTotalAssets100")));
                if (balance.ComparisonPeriodId.HasValue)
                {
                    var priorBalance = Comparison(balance);
                    var priorAssets = Sum(priorBalance, "inventory", "receivables", "cash", "other_assets");
                    var priorDebt = Sum(priorBalance, "payables", "short_debt");
                    previous.Add(Metric("working_capital", ReportText.Get("WorkingCapital"), priorAssets - priorDebt, "currency", balance.Currency, ""));
                    previous.Add(Metric("current_ratio", ReportText.Get("CurrentRatio"), Ratio(priorAssets, priorDebt), "ratio", null, ""));
                    previous.Add(Metric("equity_ratio", ReportText.Get("EquityRatio"), Ratio(Sum(priorBalance, "equity"), Sum(priorBalance, "assets"), 100), "percent", null, ""));
                }
                if (balance.BalanceDifference is not null and not 0m) blockers.Add(new("balance_sheet_difference", ReportText.Get("BalanceSheetInputsDoNotReconcile")));
                if (balance.Rows.Any(x => x.Key == "unclassified")) blockers.Add(new("balance_sheet_unclassified", ReportText.Get("ClassifyAllBalanceSheetAccountsBeforeCalculatingBalanceSheet")));
                if (!balance.Rows.SelectMany(x => x.Accounts).Any())
                {
                    blockers.Add(new("balance_evidence_missing", ReportText.Get("ContributingBalanceSheetAccountsAreRequiredToCalculateBalance")));
                    ratios = ratios.Select(x => x.Key is "working_capital" or "current_ratio" or "equity_ratio"
                        ? x with { Cells = new Dictionary<string, ReportCell>(x.Cells) { ["value"] = Amount(null, x.Cells["value"].Currency) } } : x).ToList();
                }
                warnings.AddRange(balance.Warnings.Select(x => new ReportIssue("balance_warning", x)));
                native = new { ProfitAndLoss = report, BalanceSheet = balance };
            }
            sections.Add(Table("metrics", kind == "kpis" ? ReportText.Get("FinancialKpis") : ReportText.Get("CompanyProfitability"),
                [new("label", ReportText.Get("Measure")), new("value", ReportText.Get("Value"), "number"), new("comparison", ReportText.Get("Comparison"), "number"), new("unit", ReportText.Get("Unit")), new("formula", ReportText.Get("Calculation"))],
                ratios.Select(row => row with { Cells = new Dictionary<string, ReportCell>(row.Cells)
                {
                    ["comparison"] = previous.FirstOrDefault(x => x.Key == row.Key)?.Cells["value"] ?? Amount(null)
                } })));
            warnings.Add(new("ratio_definition", ReportText.Get("MarginsRequirePositiveOperatingIncome")));
            return Result(kind, parameters, report.SourceMode, "finance-management-ratios/1.0", sections, native, sources, warnings, blockers);
        }
        return Result(kind, parameters, report.SourceMode, report.LayoutVersion, sections, report, sources, warnings, blockers);
    }

    private static ReportSection AccountSection(StatementWorkspaceReport report) => Table("accounts", ReportText.Get("ContributingAccounts"),
        [new("group", ReportText.Get("StatementGroup")), new("account", ReportText.Get("Account")), new("amount", ReportText.Get("Amount"), "money"), new("comparison", ReportText.Get("Comparison"), "money")],
        report.Rows.Where(x => x.Kind == "detail").SelectMany(g => g.Accounts.Select(a => Row(g.Key + ":" + a.Code,
            ("group", Text(StatementRowLabels.Get(g))), ("account", Text(a.Code + " " + a.Name)), ("amount", Amount(a.Amount, a.Currency)), ("comparison", Amount(a.ComparisonAmount, a.Currency))))));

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
        return [Metric("revenue", ReportText.Get("OperatingIncome"), revenue, "currency", report.Currency, ReportText.Get("AuthoritativeStatementOperatingIncome")),
            Metric("gross_profit", ReportText.Get("GrossProfit"), gross, "currency", report.Currency, ReportText.Get("OperatingIncomePlusSignedCostOfSales")),
            Metric("operating_profit", ReportText.Get("OperatingProfit"), operatingProfit, "currency", report.Currency, ReportText.Get("AuthoritativeStatementOperatingProfit")),
            Metric("net_profit", ReportText.Get("NetProfit"), net, "currency", report.Currency, ReportText.Get("AuthoritativeStatementPeriodProfit")),
            Metric("gross_margin", ReportText.Get("GrossMargin"), Ratio(gross, revenue, 100), "percent", null, ReportText.Get("GrossProfitDividedByPositiveOperatingIncome100")),
            Metric("operating_margin", ReportText.Get("OperatingMargin"), Ratio(operatingProfit, revenue, 100), "percent", null, ReportText.Get("OperatingProfitDividedByPositiveOperatingIncome100")),
            Metric("net_margin", ReportText.Get("NetMargin"), Ratio(net, revenue, 100), "percent", null, ReportText.Get("NetProfitDividedByPositiveOperatingIncome100"))];
    }
}
