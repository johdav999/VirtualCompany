using System.Globalization;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class FinanceReportProvider
{
    private async Task<ReportResult> OperationalAsync(Guid company, string kind, ReportParameters parameters, CancellationToken ct)
    {
        if (!DateOnly.TryParseExact(Value(parameters, "asOfDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new ReportingException("report_date_required", "Choose an as-of date.");
        var report = await operational.GetAsync(new(company, date, Number(parameters, "horizonDays", 14, 1, 30), Value(parameters, "currency")), ct);
        var rows = kind == "receivables_aging" ? report.Receivables : kind == "payables_aging" ? report.Payables : report.Receivables.Concat(report.Payables).ToArray();
        var sources = rows.Select(x => new ReportSource(x.Kind, x.Id.ToString(), x.Number, x.DeepLink)).ToArray();
        var sections = new List<ReportSection>();
        if (kind == "liquidity_forecast")
        {
            sections.Add(Table("forecast", $"Cash outlook through {report.ThroughDate:yyyy-MM-dd}",
                [new("currency", "Currency"), new("starting_cash", "Starting cash", "money"), new("inflows", "Expected inflows", "money"), new("outflows", "Expected outflows", "money"), new("projected_cash", "Projected cash", "money")],
                report.Totals.Select(x => Row(x.Currency, ("currency", Text(x.Currency)), ("starting_cash", Amount(x.StartingCash, x.Currency)),
                    ("inflows", Amount(x.ExpectedInflows, x.Currency)), ("outflows", Amount(x.ExpectedOutflows, x.Currency)), ("projected_cash", Amount(x.ProjectedCash, x.Currency))))));
            sections.Add(Table("cash_evidence", "Cash evidence",
                [new("account", "Account"), new("amount", "Cash", "money"), new("observed", "Source observed UTC"), new("basis", "Basis")],
                report.CashEvidence.Select(x => Row(x.AccountId.ToString(), ("account", Text(x.AccountName)), ("amount", Amount(x.Amount, x.Currency)),
                    ("observed", Text(x.SourceObservedUtc?.ToString("O"))), ("basis", Text(x.Basis))))));
        }
        else
        {
            sections.Add(Table("aging_summary", "Aging by currency and bucket",
                [new("currency", "Currency"), new("bucket", "Aging bucket"), new("amount", "Open amount", "money"), new("count", "Documents", "number")],
                rows.GroupBy(x => (x.Currency, x.Bucket)).Select(g => Row(g.Key.Currency + ":" + g.Key.Bucket,
                    ("currency", Text(g.Key.Currency)), ("bucket", Text(g.Key.Bucket)), ("amount", Amount(g.Sum(x => x.RemainingAmount), g.Key.Currency)), ("count", Amount(g.Count()))))));
        }
        sections.Add(Table("obligations", "Source obligations",
            [new("number", "Document"), new("kind", "Type"), new("counterparty", "Counterparty"), new("due", "Due date"), new("days", "Days overdue", "number"), new("amount", "Open amount", "money")],
            rows.Select(x => Row(x.Kind + ":" + x.Id, ("number", Text(x.Number)), ("kind", Text(x.Kind)), ("counterparty", Text(x.Counterparty)),
                ("due", Text(x.DueUtc.ToString("yyyy-MM-dd"))), ("days", Amount(x.DaysOverdue)), ("amount", Amount(x.RemainingAmount, x.Currency)))
                with { Sources = [new(x.Kind, x.Id.ToString(), x.Number, x.DeepLink)] })));
        var warnings = report.CoverageGaps.Select(x => new ReportIssue("source_coverage", x)).ToList();
        warnings.Add(new("obligation_basis", report.Meaning));
        if (kind == "liquidity_forecast") warnings.Add(new("forecast_assumptions", report.ForecastAssumptions));
        var blockers = new List<ReportIssue>();
        if (kind == "liquidity_forecast" && (report.Totals.Count == 0 || report.Totals.Any(x => x.StartingCash is null)))
            blockers.Add(new("cash_evidence_missing", "Starting cash evidence is required for every forecast currency."));
        return Result(kind, parameters, "operational_current_state", report.CalculationVersion, sections, report, sources, warnings, blockers);
    }

    private async Task<ReportResult> PlanningAsync(Guid company, ReportParameters parameters, CancellationToken ct)
    {
        var budget = Value(parameters, "budgetVersion") ?? throw new ReportingException("budget_version_required", "Choose one recorded budget version.");
        var report = await planning.ReportAsync(company, new(Number(parameters, "year", 0, 2000, 2100),
            Number(parameters, "month", 0, 1, 12), Number(parameters, "months", 1, 1, 12), budget,
            Currency: Value(parameters, "currency")), ct);
        var blockers = new List<ReportIssue>();
        if (!report.Sources.Any(x => x.Kind == "budget")) blockers.Add(new("budget_evidence_missing", "The selected budget version has no matching evidence in this scope."));
        var table = Table("variance", "Account budget variance",
            [new("month", "Month"), new("account", "Account"), new("cost_center", "Cost center"), new("actual", "Actual", "money"), new("budget", "Budget", "money"), new("variance", "Variance", "money"), new("percent", "Variance %", "percent")],
            report.Rows.Select(x => Row($"{x.MonthUtc:yyyy-MM}:{x.AccountId}:{x.CostCenterId}:{x.Currency}",
                ("month", Text(x.MonthUtc.ToString("yyyy-MM"))), ("account", Text(x.AccountCode + " " + x.AccountName)),
                ("cost_center", Text(report.CostCenters.FirstOrDefault(c => c.Id == x.CostCenterId)?.Name ?? "Unassigned")),
                ("actual", Amount(x.Actual, x.Currency)), ("budget", Amount(x.Budget, x.Currency)), ("variance", Amount(x.Variance, x.Currency)), ("percent", Amount(x.VariancePercent)))));
        return Result("budget_variance", parameters, "posted_journals_and_recorded_budget", report.CalculationVersion, [table], report,
            report.Sources.Select(x => new ReportSource(x.Kind, x.Id.ToString(), x.Description, x.DeepLink)),
            report.Coverage.Select(x => new ReportIssue("planning_coverage", x)), blockers);
    }

    private async Task<ReportResult> VatAsync(Guid company, ReportParameters parameters, CancellationToken ct)
    {
        var report = await vat.GetAsync(new(company, Id(parameters, "vatReturnId")), ct);
        var blockers = report.Issues.Where(x => x.IsBlocking).Select(x => new ReportIssue(x.Code, x.Explanation)).ToList();
        if (report.IsStale) blockers.Add(new("vat_return_stale", "Recalculate the VAT return in its owning workspace before retaining a current review."));
        if (report.CalculationChecksum is null) blockers.Add(new("vat_return_uncalculated", "Calculate the VAT return in its owning workspace first."));
        var table = Table("vat_boxes", $"VAT return {report.PeriodCode}, version {report.Version}",
            [new("box", "Box"), new("fact", "Fact"), new("exact", "Exact amount", "money"), new("filing", "Filing amount", "money"), new("count", "Sources", "number")],
            report.Boxes.Select(x => Row(x.BoxCode + ":" + x.FactType, ("box", Text(x.BoxCode)), ("fact", Text(x.FactType)),
                ("exact", Amount(x.ExactAmount, x.Currency)), ("filing", Amount(x.FilingAmountWithPence ?? x.FilingAmount, x.Currency)), ("count", Amount(x.SourceCount)))));
        return Result("vat", parameters, "calculated_vat_return_" + report.Status, "vat-review/1.0", [table], report,
            report.Contributions.Select(x => new ReportSource("posted_journal", x.LedgerEntryId.ToString(), x.VoucherNumber,
                $"/finance/accounting/journals?companyId={company:D}&journalId={x.LedgerEntryId:D}")).DistinctBy(x => x.Reference),
            report.Issues.Where(x => !x.IsBlocking).Select(x => new ReportIssue(x.Code, x.Explanation)), blockers);
    }
}
