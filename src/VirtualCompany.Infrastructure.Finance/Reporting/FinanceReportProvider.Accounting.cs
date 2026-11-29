using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class FinanceReportProvider
{
    private async Task<ReportResult> SuiteAsync(Guid company, string kind, ReportParameters parameters, CancellationToken ct)
    {
        var suiteKind = kind switch { "ledger_receivables_aging" => "aged_receivables", "ledger_payables_aging" => "aged_payables", _ => kind };
        var query = new GetFinancialReportSuiteQuery(company, Id(parameters, "fiscalPeriodId"), suiteKind,
            Value(parameters, "cashFlowMethod") ?? "indirect", OptionalId(parameters, "comparisonFiscalPeriodId"), PageSize: 1000);
        var report = await suite.GetAsync(query, ct);
        if (report.UsedSnapshot && report.HasMore)
            throw new ReportingException("report_snapshot_incomplete", "The retained source snapshot contains only its first page. Complete source evidence is required before this report can be retained.");
        if (query.ComparisonFiscalPeriodId.HasValue && report.ReportDefinitionVersionId is Guid definition)
        {
            var mode = await db.ReportDefinitionVersions.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == company && x.Id == definition)
                .Select(x => x.Comparison == null ? null : x.Comparison.Mode).SingleOrDefaultAsync(ct);
            if (mode == "none") throw new ReportingException("report_comparison_unsupported", "The active report definition disables comparisons. Remove the comparison period or update the definition in the accounting workspace.");
        }
        if (report.TotalLineCount > MaximumRows) throw new ReportingException("report_volume_exceeded", "The report exceeds 25,000 rows. Choose a smaller period.");
        var lines = report.Lines.ToList();
        var page = report;
        while (page.HasMore)
        {
            query = query with { Page = query.Page + 1 };
            page = await suite.GetAsync(query, ct);
            if (page.TotalLineCount != report.TotalLineCount || page.Checksum != report.Checksum || page.Lines.Count == 0 || page.Page != query.Page)
                throw new ReportingException("report_source_changed", "The source report changed during generation. Retry with stable source evidence.", true);
            lines.AddRange(page.Lines);
            if (lines.Count > MaximumRows) throw new ReportingException("report_volume_exceeded", "The report exceeds 25,000 rows.");
        }
        if (lines.Count != report.TotalLineCount || lines.Select(x => x.LineKey).Distinct().Count() != report.TotalLineCount)
            throw new ReportingException("report_source_incomplete", "The source report did not return its complete recorded line population.");
        report = report with { Lines = lines, Page = 1, PageSize = lines.Count, HasMore = false };
        var sources = lines.SelectMany(x => x.Provenance.LedgerEntryIds).Distinct().Select(id =>
            new ReportSource("posted_journal", id.ToString(), "Contributing journal", $"/finance/accounting/journals?companyId={company:D}&journalId={id:D}")).ToList();
        if (report.SnapshotId is Guid snapshot) sources.Add(new("report_snapshot", snapshot.ToString(), report.Checksum));
        var table = Table("lines", report.FiscalPeriodName,
            [new("section", "Section"), new("label", "Line"), new("amount", "Amount", "money"), new("comparison", "Comparison", "money"), new("rolling", "Rolling amount", "money")],
            lines.Select(x => Row(x.LineKey, ("section", Text(x.Section)), ("label", Text(x.Label)), ("amount", Amount(x.Amount, x.Currency)),
                ("comparison", Amount(x.ComparativeAmount, x.Currency)), ("rolling", Amount(x.RollingAmount, x.Currency)))));
        var controls = Table("controls", "Control totals",
            [new("label", "Control"), new("amount", "Amount", "money")],
            [Row("debit", ("label", Text("Total debit")), ("amount", Amount(report.ControlTotals.TotalDebit, report.Currency))),
             Row("credit", ("label", Text("Total credit")), ("amount", Amount(report.ControlTotals.TotalCredit, report.Currency))),
             Row("difference", ("label", Text("Reconciliation difference")), ("amount", Amount(report.ControlTotals.Difference, report.Currency)))]);
        return Result(kind, parameters, report.UsedSnapshot ? "immutable_snapshot" : "posted_journals_and_subledgers", report.CalculationVersion,
            [table, controls], report, sources, blockers: report.Blockers.Select(x => new ReportIssue(x.Code, x.Explanation)));
    }

    private async Task<ReportResult> TrialAsync(Guid company, ReportParameters parameters, CancellationToken ct)
    {
        var report = await accounting.GetTrialBalanceAsync(new(company, Id(parameters, "fiscalPeriodId")), ct);
        var table = Table("accounts", report.FiscalPeriodName,
            [new("account", "Account"), new("opening", "Opening", "money"), new("debit", "Debit", "money"), new("credit", "Credit", "money"), new("closing", "Closing", "money")],
            report.Accounts.Select(x => Row(x.AccountId.ToString(), ("account", Text(x.AccountCode + " " + x.AccountName)),
                ("opening", Amount(x.OpeningBalance, x.Currency)), ("debit", Amount(x.Debit, x.Currency)), ("credit", Amount(x.Credit, x.Currency)), ("closing", Amount(x.ClosingBalance, x.Currency)))));
        return Result("trial_balance", parameters, report.SourceMode, "trial-balance/1.0", [table], report,
            blockers: report.IsBalanced ? [] : [new("trial_balance_difference", "The trial balance does not balance.")]);
    }

    private async Task<ReportResult> LedgerAsync(Guid company, ReportParameters parameters, CancellationToken ct)
    {
        var query = new GetGeneralLedgerQuery(company, Id(parameters, "fiscalPeriodId"), PageSize: 1000);
        var report = await accounting.GetGeneralLedgerAsync(query, ct);
        if (report.TotalLineCount > MaximumRows) throw new ReportingException("report_volume_exceeded", "The ledger exceeds 25,000 lines. Choose a smaller period.");
        var pages = new List<GeneralLedgerReportDto> { report };
        var page = report;
        while ((long)query.Page * query.PageSize < report.TotalLineCount)
        {
            query = query with { Page = query.Page + 1 };
            page = await accounting.GetGeneralLedgerAsync(query, ct);
            if (page.TotalLineCount != report.TotalLineCount || !page.Accounts.Any(x => x.Lines.Count > 0))
                throw new ReportingException("report_source_changed", "Ledger source coverage changed during generation. Retry.", true);
            if (!page.Accounts.Select(x => (x.AccountId, x.OpeningBalance, x.Debit, x.Credit))
                .SequenceEqual(report.Accounts.Select(x => (x.AccountId, x.OpeningBalance, x.Debit, x.Credit))))
                throw new ReportingException("report_source_changed", "Ledger account control totals changed during generation. Retry.", true);
            pages.Add(page);
            if (pages.Count > MaximumRows / 1000 + 1) throw new ReportingException("report_volume_exceeded", "The ledger exceeds the report limit.");
        }
        var lines = pages.SelectMany(p => p.Accounts.SelectMany(a => a.Lines.Select(l => (Account: a, Line: l)))).ToArray();
        if (lines.Select(x => x.Line.LedgerEntryLineId).Distinct().Count() != report.TotalLineCount)
            throw new ReportingException("report_source_changed", "Ledger pages could not be reconciled to the source count. Retry.", true);
        var table = Table("ledger", report.FiscalPeriodName,
            [new("account", "Account"), new("voucher", "Voucher"), new("date", "Posting date"), new("description", "Description"), new("debit", "Debit", "money"), new("credit", "Credit", "money"), new("balance", "Running balance", "money")],
            lines.Select(x => Row(x.Line.LedgerEntryLineId.ToString(), ("account", Text(x.Account.AccountCode + " " + x.Account.AccountName)),
                ("voucher", Text(x.Line.VoucherNumber)), ("date", Text(x.Line.PostingDate.ToString("yyyy-MM-dd"))), ("description", Text(x.Line.Description)),
                ("debit", Amount(x.Line.Debit, x.Line.Currency)), ("credit", Amount(x.Line.Credit, x.Line.Currency)), ("balance", Amount(x.Line.RunningBalance, x.Line.Currency)))));
        return Result("general_ledger", parameters, report.SourceMode, "general-ledger/1.0", [table], new { Pages = pages },
            lines.Select(x => new ReportSource("posted_journal", x.Line.LedgerEntryId.ToString(), x.Line.VoucherNumber,
                $"/finance/accounting/journals?companyId={company:D}&journalId={x.Line.LedgerEntryId:D}")).DistinctBy(x => x.Reference));
    }

    private async Task<ReportResult> ReconciliationAsync(Guid company, ReportParameters parameters, CancellationToken ct)
    {
        var report = await accounting.GetControlAccountReconciliationAsync(new(company, Id(parameters, "fiscalPeriodId")), ct);
        var table = Table("controls", "Control-account differences",
            [new("role", "Control"), new("account", "Account"), new("ledger", "Ledger balance", "money"), new("source", "Source posting balance", "money"), new("difference", "Difference", "money"), new("status", "Status")],
            report.Accounts.Select(x => Row(x.RoleKey + ":" + x.AccountId, ("role", Text(x.RoleKey)), ("account", Text(x.AccountCode + " " + x.AccountName)),
                ("ledger", Amount(x.LedgerBalance, x.Currency)), ("source", Amount(x.SourcePostingBalance, x.Currency)), ("difference", Amount(x.Difference, x.Currency)),
                ("status", Text(x.IsReconciled ? "Reconciled" : "Needs review")))));
        return Result("reconciliation", parameters, "posted_journals_and_source_postings", "control-reconciliation/1.0", [table], report,
            report.Accounts.SelectMany(x => x.DifferenceJournalEntryIds).Distinct().Select(id => new ReportSource("posted_journal", id.ToString(), "Difference evidence",
                $"/finance/accounting/journals?companyId={company:D}&journalId={id:D}")),
            warnings: report.IsReconciled ? [] : [new("reconciliation_difference", "Review the listed control-account differences in the accounting workspace.")]);
    }
}
