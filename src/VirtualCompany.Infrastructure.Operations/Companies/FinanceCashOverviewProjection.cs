using System.Globalization;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Companies;

internal static class FinanceCashOverviewProjection
{
    internal sealed record ScenarioAdjustment(DateOnly Date, decimal Amount, string? Description);

    internal sealed record CashDay(DateOnly Date, decimal? Baseline, decimal? Scenario, decimal? WithExpectedSubscriptions = null);

    internal sealed record CashBalanceEvidence(Guid AccountId, string AccountName, decimal Amount,
        string Currency, DateTime? SourceObservedUtc, string? Basis, bool IsOlderThanCutoff);

    internal sealed record CurrencyForecast(string Currency, string CashEvidenceState, decimal? AvailableCash, decimal ExpectedInflows,
        decimal ExpectedOutflows, decimal? ProjectedCash, DateOnly? FirstShortfallDate, decimal? LowestProjectedCash,
        DateOnly? FirstScenarioShortfallDate, decimal? ScenarioEndingCash, IReadOnlyList<CashDay> Days,
        decimal EstimatedSubscriptionOutflows = 0m, decimal? SubscriptionAdjustedEndingCash = null,
        DateOnly? FirstSubscriptionAdjustedShortfallDate = null);

    internal sealed record RankedItem(int Rank, string Kind, string Title, string Explanation, string NextAction,
        string NavigationTarget, string? RecordType = null, Guid? RecordId = null, string? Currency = null,
        decimal? Amount = null, DateTime? DueUtc = null, string? Owner = null, DateTime? SourceUpdatedUtc = null,
        string? FollowUpHref = null);

    internal sealed record Result(Guid CompanyId, DateOnly AsOfDate, DateOnly ThroughDate, DateTime ObservedAtUtc,
        string TimeZone, string CalculationVersion, string Source, string ForecastAssumptions,
        IReadOnlyList<string> CoverageGaps, bool WorkCoverageIncomplete, string ForecastHref,
        IReadOnlyList<CashBalanceEvidence> Balances, IReadOnlyList<CurrencyForecast> Forecasts,
        IReadOnlyList<ScenarioAdjustment> HypotheticalAdjustments, IReadOnlyList<RankedItem> Items,
        SupplierSubscriptionChargeProjection? SubscriptionForecast = null);

    internal static Result Project(FinanceOperationalReportDto report, TreasuryWorkspaceDto? work,
        IReadOnlyList<ScenarioAdjustment> adjustments, bool dailyBrief, bool swedish,
        SupplierSubscriptionChargeProjection? subscriptions = null)
    {
        string Text(string en, string sv) => swedish ? sv : en;
        var dateText = report.AsOfDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var companyQuery = $"companyId={report.CompanyId:D}";
        var reportQuery = $"{companyQuery}&asOfDate={dateText}";
        var forecastHref = $"/finance/cash-forecast?{reportQuery}&horizonDays={report.ThroughDate.DayNumber - report.AsOfDate.DayNumber}";
        if (report.CurrencyFilter is not null)
            forecastHref += $"&currency={Uri.EscapeDataString(report.CurrencyFilter)}";

        var balances = report.CashEvidence.Select(account => new CashBalanceEvidence(account.AccountId,
            account.AccountName, account.Amount, account.Currency, account.SourceObservedUtc, account.Basis,
            account.SourceObservedUtc is DateTime observed && DateOnly.FromDateTime(observed) < report.AsOfDate)).ToArray();
        var projected = subscriptions is { IsTruncated: false } ? subscriptions.Items : [];
        var additionalCurrencies = projected.Select(item => item.Currency).Distinct()
            .Except(report.Totals.Select(item => item.Currency)).Order()
            .Select(code => new FinanceOperationalCurrencyDto(code, 0m, 0m, 0m, 0m, null, 0m, 0m, null));
        var forecasts = report.Totals.Concat(additionalCurrencies).Select(currency => Forecast(report, currency,
            balances.Where(balance => balance.Currency == currency.Currency).ToArray(),
            currency.Currency == report.CurrencyFilter ? adjustments : [],
            projected.Where(item => item.Currency == currency.Currency).ToArray())).ToArray();
        var items = new List<(int Order, RankedItem Item)>();

        foreach (var forecast in forecasts)
        {
            var href = report.CurrencyFilter is null
                ? $"{forecastHref}&currency={Uri.EscapeDataString(forecast.Currency)}"
                : forecastHref;
            if (forecast.FirstShortfallDate is DateOnly shortfall)
            {
                items.Add((0, new(0, "cash_shortfall", $"{Text("Projected cash shortfall", "Beräknat likviditetsunderskott")} · {forecast.Currency}",
                    $"{Text("Projected cash first falls below zero on", "Beräknad likviditet understiger noll första gången")} {shortfall:yyyy-MM-dd}.",
                    Text("Review collections and scheduled supplier payments.", "Granska kundinbetalningar och planerade leverantörsbetalningar."),
                    href, Currency: forecast.Currency, Amount: forecast.LowestProjectedCash)));
            }

            if (forecast.CashEvidenceState != "retained_at_cutoff")
            {
                items.Add((1, new(0, "cash_evidence", $"{Text("Cash evidence needs review", "Likviditetsunderlaget behöver granskas")} · {forecast.Currency}",
                    forecast.CashEvidenceState == "missing"
                        ? Text("No starting balance could be verified for this currency.", "Inget ingående saldo kunde verifieras för valutan.")
                        : Text("At least one account observation is undated or predates the report cutoff.", "Minst ett kontounderlag saknar datum eller är äldre än rapportens brytdatum."),
                    Text("Check balance sources before using this forecast to plan payments.", "Kontrollera saldokällorna innan prognosen används för betalningsplanering."),
                    $"/finance/cash-position?{companyQuery}", Currency: forecast.Currency)));
            }
        }

        if (dailyBrief && work is not null)
        {
            foreach (var task in work.Tasks.Where(task => task.Status is WorkTaskStatusValues.Blocked or
                WorkTaskStatusValues.Failed or WorkTaskStatusValues.AwaitingApproval).Take(5))
            {
                items.Add((1, new(0, "blocked_work", task.Title,
                    Text("This finance task needs a decision or additional information.", "Den här ekonomiuppgiften behöver ett beslut eller kompletterande information."),
                    Text("Open the task to review the blocker with its owner.", "Öppna uppgiften och granska hindret med ansvarig."),
                    task.NavigationTarget, "task", task.TaskId, DueUtc: task.DueUtc, Owner: task.Owner)));
            }
            foreach (var exception in work.Exceptions.Where(item => item.Kind is not ("task" or "liquidity_risk") &&
                (report.CurrencyFilter is null || item.Currency is null || item.Currency == report.CurrencyFilter))
                .OrderByDescending(item => item.PriorityScore).Take(4))
            {
                items.Add((exception.Severity is "critical" or "high" ? 1 : 4,
                    new(0, "treasury_exception", exception.Title, exception.Explanation,
                        Text("Review the supporting evidence in Treasury.", "Granska underlaget i likviditetshanteringen."),
                        exception.Action.NavigationTarget ?? $"/finance/cash-position?{companyQuery}", Currency: exception.Currency,
                        Amount: exception.Amount, SourceUpdatedUtc: exception.ObservedUtc)));
            }
        }

        AddObligations(report.Receivables.Where(row => row.DaysOverdue > 0).OrderByDescending(row => row.DaysOverdue),
            2, "overdue_receivable", Text("Overdue customer invoice", "Förfallen kundfaktura"),
            Text("Review the open balance and collection status.", "Granska utestående belopp och indrivningsstatus."));
        AddObligations(report.Payables.Where(row => DateOnly.FromDateTime(row.DueUtc) <= report.ThroughDate).OrderBy(row => row.DueUtc),
            3, "supplier_payment_due", Text("Unpaid supplier bill due within the forecast horizon", "Obetald leverantörsfaktura med förfall inom prognosperioden"),
            Text("Review the payment date and any approval needed.", "Granska betalningsdatum och eventuellt godkännande."));

        if (balances.Length == 0 && forecasts.Length == 0)
        {
            items.Add((1, new(0, "cash_evidence", Text("Cash evidence needs review", "Likviditetsunderlaget behöver granskas"),
                Text("No retained cash accounts or open obligations were available for this scope.", "Inga sparade likviditetskonton eller öppna poster fanns i detta urval."),
                Text("Review the company’s balance sources.", "Granska företagets saldokällor."),
                $"/finance/cash-position?{companyQuery}")));
        }

        return new(report.CompanyId, report.AsOfDate, report.ThroughDate, report.ObservedAtUtc, report.TimeZone,
            report.CalculationVersion, "operational", Text(
                "The forecast uses retained starting cash and current remaining amounts on booked obligations. Each amount is assumed settled in full by its due date, with overdue or same-day items placed on the first forecast day. Later settlements can change past-cutoff results. Currencies are separate. Unrecorded receipts and expenses are excluded. Hypothetical adjustments apply only to the selected currency.",
                "Prognosen använder sparade ingående saldon och aktuella kvarstående belopp på bokförda poster. Varje belopp antas regleras helt på förfallodagen. Förfallna poster och poster som förfaller på brytdatumet läggs på den första prognosdagen. Senare betalningar kan ändra resultat för tidigare brytdatum. Valutorna hålls isär. Oregistrerade in- och utbetalningar ingår inte. Hypotetiska justeringar gäller endast den valda valutan."),
            report.CoverageGaps, dailyBrief && (work is null || work.IsTruncated), forecastHref, balances, forecasts,
            adjustments, items.OrderBy(item => item.Order).Take(20)
                .Select((item, index) => item.Item with { Rank = index + 1 }).ToArray(), subscriptions);

        void AddObligations(IEnumerable<FinanceObligationRowDto> rows, int priority, string kind, string reason, string nextAction)
        {
            foreach (var row in rows.Take(5))
                items.Add((priority, new(0, kind, $"{row.Number} · {row.Counterparty}", reason, nextAction, row.DeepLink,
                    row.Kind, row.Id, row.Currency, row.RemainingAmount, row.DueUtc, SourceUpdatedUtc: row.SourceUpdatedUtc)));
        }
    }

    private static CurrencyForecast Forecast(FinanceOperationalReportDto report, FinanceOperationalCurrencyDto currency,
        IReadOnlyList<CashBalanceEvidence> balances,
        IReadOnlyList<ScenarioAdjustment> adjustments, IReadOnlyList<SupplierSubscriptionExpectedCharge> subscriptions)
    {
        var firstForecastDate = report.AsOfDate.AddDays(1);
        var cashFlows = report.Receivables.Select(row => (Row: row, Amount: row.RemainingAmount))
            .Concat(report.Payables.Select(row => (Row: row, Amount: -row.RemainingAmount)))
            .Where(item => item.Row.Currency == currency.Currency)
            .GroupBy(item => ForecastDate(DateOnly.FromDateTime(item.Row.DueUtc), firstForecastDate))
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Amount));
        var scenarioByDate = adjustments.GroupBy(change => change.Date)
            .ToDictionary(group => group.Key, group => group.Sum(change => change.Amount));
        var subscriptionsByDate = subscriptions.GroupBy(item => item.ExpectedDate)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Amount));
        var baseline = currency.StartingCash;
        var hypothetical = adjustments.Count == 0 ? null : baseline;
        var withSubscriptions = subscriptions.Count == 0 ? null : baseline;
        var points = new List<CashDay> { new(report.AsOfDate, baseline, hypothetical, withSubscriptions) };

        for (var date = firstForecastDate; date <= report.ThroughDate; date = date.AddDays(1))
        {
            var cashFlow = cashFlows.GetValueOrDefault(date);
            baseline += cashFlow;
            hypothetical += cashFlow + scenarioByDate.GetValueOrDefault(date);
            withSubscriptions += cashFlow - subscriptionsByDate.GetValueOrDefault(date);
            points.Add(new(date, baseline, hypothetical, withSubscriptions));
        }

        var evidenceState = currency.StartingCash is null ? "missing" :
            balances.Count == 0 || balances.Any(balance => balance.SourceObservedUtc is null || balance.IsOlderThanCutoff)
                ? "stale_or_undated" : "retained_at_cutoff";
        return new(currency.Currency, evidenceState, currency.StartingCash, currency.ExpectedInflows, currency.ExpectedOutflows,
            currency.ProjectedCash, points.FirstOrDefault(point => point.Baseline < 0m)?.Date,
            points.Min(point => point.Baseline), points.FirstOrDefault(point => point.Scenario < 0m)?.Date,
            hypothetical, points, subscriptions.Sum(item => item.Amount), withSubscriptions,
            points.FirstOrDefault(point => point.WithExpectedSubscriptions < 0m)?.Date);
    }

    private static DateOnly ForecastDate(DateOnly dueDate, DateOnly firstForecastDate) =>
        dueDate < firstForecastDate ? firstForecastDate : dueDate;
}
