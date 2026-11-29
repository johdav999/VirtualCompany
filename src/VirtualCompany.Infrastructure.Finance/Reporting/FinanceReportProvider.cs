using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Cockpit;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class FinanceReportProvider(
    VirtualCompanyDbContext db, ICurrentUserAccessor user, ICompanyMembershipContextResolver membership,
    ITodayWorkspaceLensResolver responsibility, IFinancialStatementWorkspaceService statements,
    IAccountingReportingService accounting, IFinancialReportSuiteService suite,
    IFinanceOperationalReportService operational, IFinanceRollingPlanningService planning,
    IVatReturnService vat, TimeProvider clock) : IReportProvider
{
    private const int MaximumRows = 25000;
    private static readonly (string Key, string Title)[] Definitions =
    [
        ("profit_loss", "Profit and loss"), ("balance_sheet", "Balance sheet"),
        ("cash_flow", "Cash flow statement"), ("budget_variance", "Budget versus actual"),
        ("receivables_aging", "Accounts receivable aging"), ("payables_aging", "Accounts payable aging"),
        ("liquidity_forecast", "Liquidity forecast"), ("cost_analysis", "Cost analysis"),
        ("profitability", "Profitability analysis"), ("vat", "VAT report"),
        ("reconciliation", "Control account reconciliation"), ("kpis", "Financial KPIs"),
        ("trial_balance", "Trial balance"), ("general_ledger", "General ledger"),
        ("equity_changes", "Changes in equity"), ("ledger_receivables_aging", "Ledger receivables aging"),
        ("ledger_payables_aging", "Ledger payables aging"), ("journal_register", "Journal register"),
        ("fixed_asset_register", "Fixed asset register"), ("tax_detail", "Tax detail"),
        ("currency", "Currency report"), ("dimension", "Dimension report")
    ];
    public string Module => "finance";
    public IReadOnlyCollection<string> ReportKeys { get; } = Definitions.Select(x => "finance." + x.Key).ToArray();

    public async Task AuthorizeAsync(Guid companyId, Guid actorUserId, string reportKey, CancellationToken cancellationToken)
    {
        if (companyId == Guid.Empty || actorUserId == Guid.Empty || !user.IsAuthenticated || user.UserId != actorUserId)
            throw new UnauthorizedAccessException();
        if (!ReportKeys.Contains(reportKey)) throw new ReportingException("report_unknown", "Choose an available Finance report.");
        var member = await membership.ResolveAsync(companyId, cancellationToken) ?? throw new UnauthorizedAccessException();
        var role = member.MembershipRole.ToStorageValue();
        var operationalAccess = IsOperational(reportKey[8..]) || reportKey == "finance.budget_variance";
        if (member.UserId != actorUserId || !(operationalAccess ? FinanceAccess.CanView(role) : FinanceAccess.CanViewAccounting(role)))
            throw new UnauthorizedAccessException();
        if (reportKey == "finance.budget_variance")
        {
            var access = await responsibility.ResolveAsync(companyId, TodayWorkspaceLenses.Finance, cancellationToken);
            if (!access.AvailableLenses.Any(x => x.Lens == TodayWorkspaceLenses.Finance)) throw new UnauthorizedAccessException();
        }
    }

    public async Task<IReadOnlyList<ReportCatalogEntry>> GetCatalogAsync(Guid companyId, Guid actorUserId, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, actorUserId, "finance.receivables_aging", ct);
        var periods = await db.FiscalPeriods.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId)
            .OrderByDescending(x => x.StartUtc).Select(x => new ReportParameterOption(x.Id.ToString(), x.Name)).ToListAsync(ct);
        var budgets = await db.Budgets.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId)
            .Select(x => x.Version).Distinct().OrderBy(x => x).ToListAsync(ct);
        var returns = await db.VatReturns.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId)
            .OrderByDescending(x => x.CreatedUtc).Take(200)
            .Select(x => new ReportParameterOption(x.Id.ToString(), x.FilingPeriod.PeriodCode + " · version " + x.Version + " · " + x.Status)).ToListAsync(ct);
        var result = new List<ReportCatalogEntry>();
        foreach (var definition in Definitions)
        {
            var key = "finance." + definition.Key;
            try { await AuthorizeAsync(companyId, actorUserId, key, ct); }
            catch (UnauthorizedAccessException) { continue; }
            var parameters = Parameters(definition.Key, periods, budgets, returns);
            var reason = parameters.Any(x => x.Key == "fiscalPeriodId") && periods.Count == 0 ? "Configure a fiscal period first." : null;
            if (definition.Key == "vat" && returns.Count == 0) reason = "Calculate a VAT return in the VAT workspace first.";
            if (definition.Key == "budget_variance" && budgets.Count == 0) reason = "Record a budget version first.";
            result.Add(new(key, Module, definition.Title, Description(definition.Key), parameters,
                ["csv", "json", "pdf", "xlsx"], true, definition.Key == "liquidity_forecast", reason is null, reason));
        }
        return result;
    }

    private IReadOnlyList<ReportParameterDefinition> Parameters(string kind, IReadOnlyList<ReportParameterOption> periods,
        IReadOnlyList<string> budgets, IReadOnlyList<ReportParameterOption> returns)
    {
        if (kind == "vat") return [new("vatReturnId", "Calculated VAT return", "select", true, Options: returns)];
        if (IsOperational(kind)) return [new("asOfDate", "As of date", "date", true,
            DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).ToString("yyyy-MM-dd")),
            new("currency", "Currency (optional)", "text"),
            .. kind == "liquidity_forecast" ? new ReportParameterDefinition[] { new("horizonDays", "Forecast days", "number", false, "14") } : []];
        if (kind == "budget_variance") return [new("year", "Year", "number", true, clock.GetUtcNow().Year.ToString()),
            new("month", "Starting month", "number", true, clock.GetUtcNow().Month.ToString()),
            new("months", "Number of months", "number", false, "1"),
            new("budgetVersion", "Budget version", "select", true, Options: budgets.Select(x => new ReportParameterOption(x, x)).ToArray()),
            new("currency", "Currency (optional)", "text")];
        var result = new List<ReportParameterDefinition> { new("fiscalPeriodId", "Fiscal period", "select", true, Options: periods) };
        if (kind is "profit_loss" or "balance_sheet" or "cost_analysis" or "profitability" or "kpis" or "cash_flow" or "equity_changes")
            result.Add(new("comparisonFiscalPeriodId", "Comparison period (optional)", "select", Options: periods));
        if (kind is "profit_loss" or "balance_sheet")
        {
            result.Add(new("snapshotId", "Retained statement ID (optional)", "text"));
            result.Add(new("comparisonSnapshotId", "Retained comparison ID (optional)", "text"));
        }
        if (kind == "cash_flow") result.Add(new("cashFlowMethod", "Cash flow method", "select", false, "indirect",
            [new("indirect", "Indirect"), new("direct", "Direct")]));
        return result;
    }

    public async Task<ReportResult> GenerateAsync(Guid companyId, Guid actorUserId, string reportKey, ReportParameters parameters, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, actorUserId, reportKey, ct);
        var kind = reportKey[8..];
        var allowed = Parameters(kind, [], [], []).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        if (parameters?.Values is null || parameters.Values.Count > 20 || parameters.Values.Any(x => !allowed.Contains(x.Key) || x.Value?.Length > 200))
            throw new ReportingException("report_parameters_invalid", "Choose only supported report filters.");
        try
        {
            var result = kind switch
            {
                "profit_loss" or "balance_sheet" or "cost_analysis" or "profitability" or "kpis" => await StatementAsync(companyId, kind, parameters, ct),
                "trial_balance" => await TrialAsync(companyId, parameters, ct),
                "general_ledger" => await LedgerAsync(companyId, parameters, ct),
                "reconciliation" => await ReconciliationAsync(companyId, parameters, ct),
                "budget_variance" => await PlanningAsync(companyId, parameters, ct),
                "vat" => await VatAsync(companyId, parameters, ct),
                _ when IsOperational(kind) => await OperationalAsync(companyId, kind, parameters, ct),
                _ => await SuiteAsync(companyId, kind, parameters, ct)
            };
            if (result.Sections.Sum(x => x.Rows.Count) > MaximumRows)
                throw new ReportingException("report_volume_exceeded", "The report exceeds 25,000 rows. Choose a smaller reporting period.");
            return AttachCharts(result);
        }
        catch (FinancialReportException exception) { throw new ReportingException(exception.ReasonCode, exception.Message, exception.IsConflict); }
        catch (AccountingConfigurationException exception) { throw new ReportingException(exception.ReasonCode, exception.Message, exception.IsConflict); }
        catch (AccountingAuthorityException exception) { throw new ReportingException(exception.ReasonCode, exception.Message, exception.IsConflict); }
        catch (AccountingExportException exception) { throw new ReportingException(exception.ReasonCode, exception.Message, exception.IsConflict); }
        catch (VatReturnOperationException exception) { throw new ReportingException(exception.Code, exception.Message); }
        catch (FinancialStatementMappingCommandException exception) { throw new ReportingException(exception.Code, exception.Message, exception.StatusCode == 409); }
        catch (FinanceNotInitializedException) { throw new ReportingException("finance_not_initialized", "Complete Finance setup before generating this report."); }
        catch (FinanceValidationException exception) { throw new ReportingException("finance_validation_failed", exception.Message); }
        catch (InvalidOperationException exception) when (exception.Message is
            "Statement lines contain multiple currencies. Resolve currency reporting before displaying aggregated totals." or
            "Reports in different currencies cannot be compared without conversion.")
        { throw new ReportingException("report_currency_mismatch", exception.Message); }
    }

    public async Task<ReportParameters> ResolveScheduledParametersAsync(Guid companyId, Guid actorUserId, string reportKey,
        ReportParameters parameters, string periodPolicy, DateOnly localOccurrence, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, actorUserId, reportKey, ct);
        if (periodPolicy == "fixed") return parameters;
        if (periodPolicy == "current_day")
        {
            if (!IsOperational(reportKey[8..])) throw new ReportingException("report_period_policy_invalid", "Current day applies to operational aging and liquidity reports.");
            return new(new Dictionary<string, string>(parameters.Values) { ["asOfDate"] = localOccurrence.ToString("yyyy-MM-dd") });
        }
        if (periodPolicy != "previous_month") throw new ReportingException("report_period_policy_invalid", "Choose previous month or fixed filters.");
        var start = new DateTime(localOccurrence.Year, localOccurrence.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(-1);
        var end = start.AddMonths(1);
        var values = new Dictionary<string, string>(parameters.Values);
        var kind = reportKey[8..];
        if (IsOperational(kind)) values["asOfDate"] = DateOnly.FromDateTime(end.AddDays(-1)).ToString("yyyy-MM-dd");
        else if (kind == "budget_variance")
        {
            values["year"] = start.Year.ToString(); values["month"] = start.Month.ToString(); values["months"] = "1";
        }
        else if (kind == "vat")
            throw new ReportingException("report_vat_fixed_version_required", "VAT schedules require fixed filters identifying a calculated VAT return.");
        else
        {
            var periods = await db.FiscalPeriods.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && x.StartUtc == start && x.EndUtc == end)
                .Select(x => x.Id).ToListAsync(ct);
            if (periods.Count != 1) throw new ReportingException("report_period_unavailable", "A unique fiscal period matching the previous calendar month is required.");
            values["fiscalPeriodId"] = periods[0].ToString();
            if (Value(parameters, "comparisonFiscalPeriodId") is not null)
                throw new ReportingException("report_schedule_comparison_invalid", "A moving previous-month schedule requires an empty comparison period. Use fixed filters for an explicit comparison.");
            if (Value(parameters, "snapshotId") is not null || Value(parameters, "comparisonSnapshotId") is not null)
                throw new ReportingException("report_schedule_snapshot_invalid", "A moving previous-month schedule requires automatic snapshot selection. Use fixed filters for retained statement IDs.");
        }
        return new(values);
    }

    private static bool IsOperational(string key) => key is "receivables_aging" or "payables_aging" or "liquidity_forecast";
    private static bool IsSuite(string key) => FinancialReportKinds.Supported.Contains(key) || key is "ledger_receivables_aging" or "ledger_payables_aging";
    private static string? Value(ReportParameters parameters, string key) => parameters.Values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
    private static Guid Id(ReportParameters parameters, string key) => OptionalId(parameters, key) ?? throw new ReportingException("report_parameter_required", $"Choose {key}.");
    private static Guid? OptionalId(ReportParameters parameters, string key)
    {
        var value = Value(parameters, key);
        if (value is null) return null;
        return Guid.TryParse(value, out var id) && id != Guid.Empty ? id : throw new ReportingException("report_parameter_invalid", $"Choose a valid {key}.");
    }
    private static int Number(ReportParameters parameters, string key, int fallback, int min, int max)
    {
        var value = Value(parameters, key);
        if (value is null) return fallback;
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= min && number <= max
            ? number : throw new ReportingException("report_parameter_invalid", $"Choose {key} between {min} and {max}.");
    }
    private static ReportCell Text(string? value) => new(Text: value);
    private static ReportCell Amount(decimal? value, string? currency = null) => new(Number: value, Currency: currency);
    private static ReportRow Row(string key, params (string Key, ReportCell Value)[] cells) => new(key, cells.ToDictionary(x => x.Key, x => x.Value));
    private static ReportSection Table(string key, string title, ReportColumn[] columns, IEnumerable<ReportRow> rows) => new(key, title, columns, rows.ToArray());
    private static string Description(string kind) => kind switch
    {
        "profitability" => "Company profit and margins from the authoritative profit and loss statement.",
        "cost_analysis" => "Company expenses by statement group and account, including comparative amounts.",
        "kpis" => "Profitability and balance-sheet ratios with explicit formulas and unavailable denominators.",
        "liquidity_forecast" => "Recorded cash and open obligations, with assumptions and freshness evidence.",
        "vat" => "Review a calculated VAT return and its source evidence.",
        _ => "Authoritative Finance report with retained source evidence."
    };
    private ReportResult Result(string kind, ReportParameters parameters, string basis, string version,
        IEnumerable<ReportSection> sections, object native, IEnumerable<ReportSource>? sources = null,
        IEnumerable<ReportIssue>? warnings = null, IEnumerable<ReportIssue>? blockers = null) =>
        new("finance." + kind, Definitions.Single(x => x.Key == kind).Title, clock.GetUtcNow().UtcDateTime,
            basis, version, parameters, sections.ToArray(), warnings?.ToArray() ?? [], blockers?.ToArray() ?? [],
            sources?.ToArray() ?? [], JsonSerializer.SerializeToElement(native));
}
