using System.Text.Json;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Shared;
using VirtualCompany.Shared.Reporting;
using static VirtualCompany.Infrastructure.Operations.Reporting.FinanceReportingAgentReadService;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

internal static class FinanceReportRunLineEvidence
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static object Read(ReportRunDetail run, string sectionKey, string rowKey, int offset, int pageSize)
    {
        var result = run.Result ?? throw new ReportingException("report_result_unavailable",
            Text("This saved report has no result. Check its status in report history.",
                "Den sparade rapporten saknar resultat. Kontrollera statusen i rapporthistoriken."));
        var section = result.Sections.FirstOrDefault(section => section.Key == sectionKey);
        var row = section?.Rows.FirstOrDefault(row => row.Key == rowKey);
        if (section is null || row is null)
            throw new ReportingException("report_row_not_found",
                Text("Choose a section and row from this saved report.", "Välj ett avsnitt och en rad från den sparade rapporten."));

        var evidenceReport = result;
        var evidenceSectionKey = section.Key;
        if (result.ReportKey == "reporting.pack" && result.NativePayload is { ValueKind: JsonValueKind.Array } pack)
        {
            foreach (var child in pack.Deserialize<ReportResult[]>(Json) ?? [])
            {
                var matchingSection = child.Sections.FirstOrDefault(childSection =>
                    section.Key == $"{child.ReportKey}.{childSection.Key}");
                if (matchingSection is null) continue;
                evidenceReport = child;
                evidenceSectionKey = matchingSection.Key;
                break;
            }
        }

        var sources = ReadSources(run.Summary.CompanyId, evidenceReport, evidenceSectionKey, row)
            .DistinctBy(source => (source.Kind, source.Reference)).ToArray();
        return new
        {
            Run = run.Summary,
            Url = RunUrl(run.Summary),
            evidenceReport.ReportKey,
            evidenceReport.Parameters,
            evidenceReport.Basis,
            evidenceReport.CalculationVersion,
            evidenceReport.GeneratedUtc,
            evidenceReport.Warnings,
            evidenceReport.Blockers,
            Section = new { section.Key, section.Title, section.Columns },
            Row = row with { Sources = null },
            Sources = sources.Skip(offset).Take(pageSize).ToArray(),
            SourceCount = sources.Length,
            SourceOffset = offset,
            NextSourceOffset = offset + pageSize < sources.Length ? (int?)(offset + pageSize) : null,
            Coverage = sources.Length == 0 ? "no_sources_retained_for_row" : "retained_row_sources"
        };
    }

    private static IEnumerable<ReportSource> ReadSources(Guid companyId, ReportResult report, string sectionKey, ReportRow row)
    {
        if (row.Sources is { Count: > 0 })
            return row.Sources;
        if (report.NativePayload is not { ValueKind: JsonValueKind.Object } native)
            return [];

        return (report.ReportKey, sectionKey) switch
        {
            ("finance.profit_loss" or "finance.balance_sheet", "statement" or "accounts") =>
                StatementAccounts(companyId, native, sectionKey, row),
            ("finance.cash_flow" or "finance.ledger_receivables_aging" or "finance.ledger_payables_aging", "lines") =>
                PostingEvidence(companyId, native, row),
            ("finance.budget_variance", "variance") => PlanningSources(companyId, native, row),
            ("finance.receivables_aging" or "finance.payables_aging", "aging_summary") =>
                AgingSources(companyId, native, report.ReportKey, row),
            _ => []
        };
    }

    private static IEnumerable<ReportSource> StatementAccounts(Guid companyId, JsonElement native, string sectionKey, ReportRow row)
    {
        var statement = native.Deserialize<StatementWorkspaceReport>(Json);
        if (statement?.CompanyId != companyId)
            return [];

        var accounts = sectionKey == "statement"
            ? statement.Rows.FirstOrDefault(line => line.Key == row.Key)?.Accounts ?? []
            : statement.Rows.SelectMany(line => line.Accounts.Where(account => row.Key == $"{line.Key}:{account.Code}"));
        return accounts.Select(account => new ReportSource("account", account.AccountId?.ToString() ?? account.Code,
            $"{account.Code} {account.Name}", account.AccountId is Guid accountId
                ? $"/finance/accounting/reports?companyId={companyId:D}&periodId={statement.PeriodId:D}&view=ledger&accountId={accountId:D}"
                : null));
    }

    private static IEnumerable<ReportSource> PostingEvidence(Guid companyId, JsonElement native, ReportRow row)
    {
        var report = native.Deserialize<CompleteFinancialReportDto>(Json);
        var provenance = report?.CompanyId == companyId
            ? report.Lines.FirstOrDefault(line => line.LineKey == row.Key)?.Provenance
            : null;
        if (provenance is null)
            return [];

        return provenance.LedgerEntryIds.Select(id => new ReportSource("posted_journal", id.ToString("D"),
                Text("Contributing journal", "Bidragande verifikation"),
                $"/finance/accounting/journals?companyId={companyId:D}&journalId={id:D}"))
            .Concat(provenance.DocumentIds.Select(id => new ReportSource("document", id.ToString("D"),
                Text("Source document", "Källdokument"))));
    }

    private static IEnumerable<ReportSource> PlanningSources(Guid companyId, JsonElement native, ReportRow row)
    {
        var report = native.Deserialize<FinancePlanningReport>(Json);
        var line = report?.CompanyId == companyId ? report.Rows.FirstOrDefault(line =>
            row.Key == $"{line.MonthUtc:yyyy-MM}:{line.AccountId}:{line.CostCenterId}:{line.Currency}") : null;
        if (line is null || report is null)
            return [];

        return report.Sources.Where(source => source.MonthUtc == line.MonthUtc && source.AccountId == line.AccountId &&
                source.CostCenterId == line.CostCenterId && source.Currency == line.Currency)
            .Select(source => new ReportSource(source.Kind, source.Id.ToString("D"), source.Description, source.DeepLink));
    }

    private static IEnumerable<ReportSource> AgingSources(Guid companyId, JsonElement native, string reportKey, ReportRow row)
    {
        var report = native.Deserialize<FinanceOperationalReportDto>(Json);
        if (report?.CompanyId != companyId)
            return [];

        var obligations = reportKey == "finance.receivables_aging" ? report.Receivables : report.Payables;
        return obligations.Where(obligation => row.Key == $"{obligation.Currency}:{obligation.Bucket}")
            .Select(obligation => new ReportSource(obligation.Kind, obligation.Id.ToString("D"), obligation.Number, obligation.DeepLink));
    }
}
