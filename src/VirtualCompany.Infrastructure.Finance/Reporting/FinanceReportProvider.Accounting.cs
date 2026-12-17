using VirtualCompany.Infrastructure.Finance.Reporting;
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
            throw new ReportingException("report_snapshot_incomplete", ReportText.Get("TheRetainedSourceSnapshotContainsOnlyItsFirstPage"));
        if (query.ComparisonFiscalPeriodId.HasValue && report.ReportDefinitionVersionId is Guid definition)
        {
            var mode = await db.ReportDefinitionVersions.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == company && x.Id == definition)
                .Select(x => x.Comparison == null ? null : x.Comparison.Mode).SingleOrDefaultAsync(ct);
            if (mode == "none") throw new ReportingException("report_comparison_unsupported", ReportText.Get("TheActiveReportDefinitionDisablesComparisonsRemoveTheComparison"));
        }
        if (report.TotalLineCount > MaximumRows) throw new ReportingException("report_volume_exceeded", ReportText.Get("TheReportExceeds25000RowsChooseASmaller"));
        var lines = report.Lines.ToList();
        var page = report;
        while (page.HasMore)
        {
            query = query with { Page = query.Page + 1 };
            page = await suite.GetAsync(query, ct);
            if (page.TotalLineCount != report.TotalLineCount || page.Checksum != report.Checksum || page.Lines.Count == 0 || page.Page != query.Page)
                throw new ReportingException("report_source_changed", ReportText.Get("TheSourceReportChangedDuringGenerationRetryWithStable"), true);
            lines.AddRange(page.Lines);
            if (lines.Count > MaximumRows) throw new ReportingException("report_volume_exceeded", ReportText.Get("TheReportExceeds25000Rows"));
        }
        if (lines.Count != report.TotalLineCount || lines.Select(x => x.LineKey).Distinct().Count() != report.TotalLineCount)
            throw new ReportingException("report_source_incomplete", ReportText.Get("TheSourceReportDidNotReturnItsCompleteRecorded"));
        report = report with { Lines = lines, Page = 1, PageSize = lines.Count, HasMore = false };
        var sources = lines.SelectMany(x => x.Provenance.LedgerEntryIds).Distinct().Select(id =>
            new ReportSource("posted_journal", id.ToString(), ReportText.Get("ContributingJournal"), $"/finance/accounting/journals?companyId={company:D}&journalId={id:D}")).ToList();
        if (report.SnapshotId is Guid snapshot) sources.Add(new("report_snapshot", snapshot.ToString(), report.Checksum));
        var table = Table("lines", report.FiscalPeriodName,
            [new("section", ReportText.Get("Section")), new("label", ReportText.Get("Line")), new("amount", ReportText.Get("Amount"), "money"), new("comparison", ReportText.Get("Comparison"), "money"), new("rolling", ReportText.Get("RollingAmount"), "money")],
            lines.Select(x => Row(x.LineKey, ("section", Text(x.Section)), ("label", Text(x.Label)), ("amount", Amount(x.Amount, x.Currency)),
                ("comparison", Amount(x.ComparativeAmount, x.Currency)), ("rolling", Amount(x.RollingAmount, x.Currency)))));
        var controls = Table("controls", ReportText.Get("ControlTotals"),
            [new("label", ReportText.Get("Control")), new("amount", ReportText.Get("Amount"), "money")],
            [Row("debit", ("label", Text(ReportText.Get("TotalDebit"))), ("amount", Amount(report.ControlTotals.TotalDebit, report.Currency))),
             Row("credit", ("label", Text(ReportText.Get("TotalCredit"))), ("amount", Amount(report.ControlTotals.TotalCredit, report.Currency))),
             Row("difference", ("label", Text(ReportText.Get("ReconciliationDifference"))), ("amount", Amount(report.ControlTotals.Difference, report.Currency)))]);
        return Result(kind, parameters, report.UsedSnapshot ? "immutable_snapshot" : "posted_journals_and_subledgers", report.CalculationVersion,
            [table, controls], report, sources, blockers: report.Blockers.Select(x => new ReportIssue(x.Code, x.Explanation)));
    }

    private async Task<ReportResult> TrialAsync(Guid company, ReportParameters parameters, CancellationToken ct)
    {
        var report = await accounting.GetTrialBalanceAsync(new(company, Id(parameters, "fiscalPeriodId")), ct);
        var table = Table("accounts", report.FiscalPeriodName,
            [new("account", ReportText.Get("Account")), new("opening", ReportText.Get("Opening"), "money"), new("debit", ReportText.Get("Debit"), "money"), new("credit", ReportText.Get("Credit"), "money"), new("closing", ReportText.Get("Closing"), "money")],
            report.Accounts.Select(x => Row(x.AccountId.ToString(), ("account", Text(x.AccountCode + " " + x.AccountName)),
                ("opening", Amount(x.OpeningBalance, x.Currency)), ("debit", Amount(x.Debit, x.Currency)), ("credit", Amount(x.Credit, x.Currency)), ("closing", Amount(x.ClosingBalance, x.Currency)))));
        return Result("trial_balance", parameters, report.SourceMode, "trial-balance/1.0", [table], report,
            blockers: report.IsBalanced ? [] : [new("trial_balance_difference", ReportText.Get("TheTrialBalanceDoesNotBalance"))]);
    }

    private async Task<ReportResult> LedgerAsync(Guid company, ReportParameters parameters, CancellationToken ct)
    {
        var query = new GetGeneralLedgerQuery(company, Id(parameters, "fiscalPeriodId"), PageSize: 1000);
        var report = await accounting.GetGeneralLedgerAsync(query, ct);
        if (report.TotalLineCount > MaximumRows) throw new ReportingException("report_volume_exceeded", ReportText.Get("TheLedgerExceeds25000LinesChooseASmaller"));
        var pages = new List<GeneralLedgerReportDto> { report };
        var page = report;
        while ((long)query.Page * query.PageSize < report.TotalLineCount)
        {
            query = query with { Page = query.Page + 1 };
            page = await accounting.GetGeneralLedgerAsync(query, ct);
            if (page.TotalLineCount != report.TotalLineCount || !page.Accounts.Any(x => x.Lines.Count > 0))
                throw new ReportingException("report_source_changed", ReportText.Get("LedgerSourceCoverageChangedDuringGenerationRetry"), true);
            if (!page.Accounts.Select(x => (x.AccountId, x.OpeningBalance, x.Debit, x.Credit))
                .SequenceEqual(report.Accounts.Select(x => (x.AccountId, x.OpeningBalance, x.Debit, x.Credit))))
                throw new ReportingException("report_source_changed", ReportText.Get("LedgerAccountControlTotalsChangedDuringGenerationRetry"), true);
            pages.Add(page);
            if (pages.Count > MaximumRows / 1000 + 1) throw new ReportingException("report_volume_exceeded", ReportText.Get("TheLedgerExceedsTheReportLimit"));
        }
        var lines = pages.SelectMany(p => p.Accounts.SelectMany(a => a.Lines.Select(l => (Account: a, Line: l)))).ToArray();
        if (lines.Select(x => x.Line.LedgerEntryLineId).Distinct().Count() != report.TotalLineCount)
            throw new ReportingException("report_source_changed", ReportText.Get("LedgerPagesCouldNotBeReconciledToTheSource"), true);
        var table = Table("ledger", report.FiscalPeriodName,
            [new("account", ReportText.Get("Account")), new("voucher", ReportText.Get("Voucher")), new("date", ReportText.Get("PostingDate")), new("description", ReportText.Get("Description")), new("debit", ReportText.Get("Debit"), "money"), new("credit", ReportText.Get("Credit"), "money"), new("balance", ReportText.Get("RunningBalance"), "money")],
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
        var table = Table("controls", ReportText.Get("ControlAccountDifferences"),
            [new("role", ReportText.Get("Control")), new("account", ReportText.Get("Account")), new("ledger", ReportText.Get("LedgerBalance"), "money"), new("source", ReportText.Get("SourcePostingBalance"), "money"), new("difference", ReportText.Get("Difference"), "money"), new("status", ReportText.Get("Status"))],
            report.Accounts.Select(x => Row(x.RoleKey + ":" + x.AccountId, ("role", Text(x.RoleKey)), ("account", Text(x.AccountCode + " " + x.AccountName)),
                ("ledger", Amount(x.LedgerBalance, x.Currency)), ("source", Amount(x.SourcePostingBalance, x.Currency)), ("difference", Amount(x.Difference, x.Currency)),
                ("status", Text(x.IsReconciled ? ReportText.Get("Reconciled") : ReportText.Get("NeedsReview"))))));
        return Result("reconciliation", parameters, "posted_journals_and_source_postings", "control-reconciliation/1.0", [table], report,
            report.Accounts.SelectMany(x => x.DifferenceJournalEntryIds).Distinct().Select(id => new ReportSource("posted_journal", id.ToString(), ReportText.Get("DifferenceEvidence"),
                $"/finance/accounting/journals?companyId={company:D}&journalId={id:D}")),
            warnings: report.IsReconciled ? [] : [new("reconciliation_difference", ReportText.Get("ReviewTheListedControlAccountDifferencesInTheAccounting"))]);
    }
}
