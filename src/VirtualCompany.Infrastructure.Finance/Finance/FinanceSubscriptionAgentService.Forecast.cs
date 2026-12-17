using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class FinanceSubscriptionAgentService
{
    private const int AgreementLimit = 200;
    private const int MatchLimit = 1_000;

    private async Task<InternalToolExecutionResponse> ReviewCostsAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        var company = request.CompanyId;
        var selected = OptionalId(request, "subscriptionId");
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var through = ReadDate(request.Payload.GetValueOrDefault("to")) ?? today;
        var from = ReadDate(request.Payload.GetValueOrDefault("from")) ?? through.AddYears(-1);
        if (from > through || through > today || through.DayNumber - from.DayNumber > 730 || through == DateOnly.MaxValue)
            throw new ArgumentException("date range");
        if (selected is Guid id && await subscriptions.GetAsync(new GetSupplierSubscriptionQuery(company, id), ct) is null)
            return Missing();
        var first = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var end = through.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var matches = await db.SupplierSubscriptionBillMatches.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == company && item.Subscription.CompanyId == company && item.Bill.CompanyId == company &&
                (!selected.HasValue || item.SubscriptionId == selected) &&
                item.ExpectedBillDateUtc >= first && item.ExpectedBillDateUtc < end &&
                item.Status != SupplierSubscriptionMatchStatuses.Rejected &&
                item.Bill.PostingStatus != FinanceDocumentPostingStatuses.Cancelled &&
                item.Bill.DocumentKind != FinanceDocumentKinds.SupplierCreditNote)
            .OrderByDescending(item => item.ExpectedBillDateUtc).ThenBy(item => item.Id).Take(MatchLimit + 1)
            .Select(item => new { item.SubscriptionId, Agreement = item.Subscription.Name, item.BillId, item.Bill.BillNumber,
                item.Bill.Currency, item.ExpectedBillDateUtc, item.ExpectedAmount, item.ActualAmount, item.AmountVariance,
                item.Status, item.MatchMethod, Tolerance = item.Subscription.AmountTolerance })
            .ToArrayAsync(ct);
        if (matches.Length > MatchLimit)
            return Failure("finance_subscription_cost_scope_too_broad", "Choose a shorter date range or one subscription to review costs.",
                "Välj en kortare period eller ett abonnemang för att granska kostnaderna.");

        var byCurrency = matches.Where(item => item.Status == SupplierSubscriptionMatchStatuses.Confirmed)
            .GroupBy(item => item.Currency).OrderBy(group => group.Key)
            .Select(group => new { Currency = group.Key, RecordedCost = group.Sum(item => item.ActualAmount),
                RecordedExpectedAmount = group.Sum(item => item.ExpectedAmount), ConfirmedBillCount = group.Count() }).ToArray();
        var changes = matches.Where(item => Math.Abs(item.AmountVariance) > item.Tolerance)
            .OrderByDescending(item => Math.Abs(item.AmountVariance)).ThenByDescending(item => item.ExpectedBillDateUtc).ToArray();
        var duplicatePeriods = matches.GroupBy(item => new { item.SubscriptionId, item.Agreement, item.ExpectedBillDateUtc, item.Currency })
            .Where(group => group.Select(item => item.BillId).Distinct().Count() > 1)
            .OrderByDescending(group => group.Key.ExpectedBillDateUtc).ToArray();
        return Success(company, Text("Subscription costs and matching exceptions were reviewed.",
            "Abonnemangskostnader och matchningsavvikelser har granskats."), new
        {
            From = from, Through = through, Currencies = byCurrency, PriceVarianceCount = changes.Length,
            PriceVariances = changes.Take(PageSize).Select(item => new { item.SubscriptionId, item.Agreement, item.BillId,
                item.BillNumber, item.Currency, item.ExpectedAmount, item.ActualAmount, item.AmountVariance, item.Tolerance,
                item.Status, item.MatchMethod, Path = BillPath(company, item.BillId) }).ToArray(),
            PossibleDuplicatePeriodCount = duplicatePeriods.Length,
            PossibleDuplicatePeriods = duplicatePeriods.Take(PageSize).Select(group => new { group.Key.SubscriptionId,
                group.Key.Agreement, group.Key.ExpectedBillDateUtc, group.Key.Currency,
                Bills = group.Take(PageSize).Select(item => new { item.BillId, item.BillNumber, item.Status,
                    Path = BillPath(company, item.BillId) }).ToArray() }).ToArray(),
            Basis = Text("Recorded costs include confirmed bill matches. Variances use the current agreement tolerance. Multiple bills in a period need review.",
                "Registrerade kostnader omfattar bekräftade fakturamatchningar. Avvikelser bedöms mot nuvarande avtalstolerans. Flera fakturor i samma period behöver granskas.")
        }, AgreementPath(company, selected));
    }

    private async Task<InternalToolExecutionResponse> ForecastChargesAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        var company = request.CompanyId;
        var selected = OptionalId(request, "subscriptionId");
        if (selected is Guid id && await subscriptions.GetAsync(new GetSupplierSubscriptionQuery(company, id), ct) is null)
            return Missing();
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var asOf = ReadDate(request.Payload.GetValueOrDefault("asOfDate")) ?? today;
        var horizon = request.Payload.GetValueOrDefault("horizonDays")?.GetValue<int>() ?? 30;
        var currency = Value(request, "currency", 3);
        if (horizon is < 1 or > 30 || asOf.Year < 1900 || asOf > today ||
            currency is not null && (currency.Length != 3 || currency.Any(letter => letter is < 'A' or > 'Z')))
            throw new ArgumentException("forecast");
        var baseline = await operationalReports.GetAsync(new(company, asOf, horizon, currency), ct);
        if (baseline.CompanyId != company) return Missing();
        var expected = await ProjectExpectedChargesAsync(baseline, selected, ct);
        var codes = expected.Items.Select(item => item.Currency).Concat(baseline.Totals.Select(item => item.Currency)).Distinct().Order();
        var totals = codes.Select(code =>
        {
            var existing = baseline.Totals.SingleOrDefault(item => item.Currency == code);
            var extra = expected.Items.Where(item => item.Currency == code).Sum(item => item.Amount);
            return new { Currency = code, RecordedExpectedOutflows = existing?.ExpectedOutflows ?? 0m,
                EstimatedSubscriptionOutflows = extra, BookedForecastEndingCash = existing?.ProjectedCash,
                SubscriptionAdjustedEndingCash = expected.IsTruncated ? null : existing?.ProjectedCash - extra };
        }).ToArray();
        return Success(company, Text("Expected subscription charges were projected by currency.",
            "Förväntade abonnemangsavgifter har beräknats per valuta."),
            new { baseline.AsOfDate, baseline.ThroughDate, baseline.ObservedAtUtc, baseline.CalculationVersion,
                SubscriptionForecast = expected, Currencies = totals, BaselineHasCoverageGaps = baseline.CoverageGaps.Count > 0,
                BookedForecastPath = FormattableString.Invariant($"/finance/cash-forecast?companyId={company:D}&asOfDate={asOf:yyyy-MM-dd}&horizonDays={horizon}") +
                    (currency is null ? "" : $"&currency={currency}") },
            AgreementPath(company, selected));
    }

    public async Task<SupplierSubscriptionChargeProjection> ProjectExpectedChargesAsync(FinanceOperationalReportDto baseline,
        Guid? subscriptionId, CancellationToken ct)
    {
        if (baseline.CompanyId == Guid.Empty || baseline.ThroughDate <= baseline.AsOfDate ||
            baseline.ThroughDate.DayNumber - baseline.AsOfDate.DayNumber > 30)
            throw new ArgumentException(nameof(baseline));
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var assumptions = Text(
            "Estimated charges use current active agreements and their billing dates. Linked bills and receipts are excluded from estimated charges. Possible matches need review. Estimates use billing dates as cash timing and stop at the recorded end date.",
            "Uppskattade avgifter utgår från aktiva avtal och deras faktureringsdatum. Länkade fakturor och kvitton ingår inte i uppskattningen. Möjliga matchningar behöver granskas. Faktureringsdatum används som betalningstidpunkt och prognosen stannar vid registrerat slutdatum.");
        if (baseline.AsOfDate < today)
            return new([], false, true, 0, 0, Text("Current subscription terms cannot reconstruct a historical forecast.",
                "Aktuella abonnemangsvillkor kan inte återskapa en historisk prognos."));

        var first = baseline.AsOfDate.AddDays(1);
        var untilUtc = baseline.ThroughDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var cutoffUtc = first.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var company = baseline.CompanyId;
        var agreements = await db.SupplierSubscriptions.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == company && item.Counterparty.CompanyId == company &&
                (!subscriptionId.HasValue || item.Id == subscriptionId) &&
                (baseline.CurrencyFilter == null || item.Currency == baseline.CurrencyFilter) &&
                item.Status == SupplierSubscriptionStatuses.Active && item.StartDateUtc <= untilUtc &&
                item.NextExpectedBillDateUtc <= untilUtc && (item.EndDateUtc == null || item.EndDateUtc >= cutoffUtc))
            .OrderBy(item => item.NextExpectedBillDateUtc).ThenBy(item => item.Id).Take(AgreementLimit + 1)
            .Select(item => new { item.Id, item.Name, Supplier = item.Counterparty.Name, item.Currency, item.ExpectedAmount,
                item.Cadence, item.BillingDay, item.NextExpectedBillDateUtc, item.EndDateUtc, item.UpdatedUtc }).ToArrayAsync(ct);
        if (agreements.Length > AgreementLimit)
            return new([], true, false, 0, 0, Text("Agreement coverage exceeds the forecast limit. Choose a currency or one subscription.",
                "Fler avtal omfattas än prognosen kan visa. Välj en valuta eller ett abonnemang."));

        var agreementIds = agreements.Select(item => item.Id).ToArray();
        var coveredPeriods = await db.SupplierSubscriptionBillMatches.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == company && agreementIds.Contains(item.SubscriptionId) && item.Bill.CompanyId == company &&
                item.ExpectedBillDateUtc >= cutoffUtc && item.ExpectedBillDateUtc <= untilUtc &&
                item.Status != SupplierSubscriptionMatchStatuses.Rejected && item.Bill.ReceivedUtc < cutoffUtc &&
                item.Bill.PostingStatus != FinanceDocumentPostingStatuses.Cancelled &&
                item.Bill.DocumentKind != FinanceDocumentKinds.SupplierCreditNote)
            .Select(item => new { item.SubscriptionId, item.ExpectedBillDateUtc, item.Status, item.MatchMethod, item.BillId })
            .ToArrayAsync(ct);
        var payables = baseline.Payables.Select(item => item.Id).ToHashSet();
        var byPeriod = coveredPeriods.ToLookup(item => (item.SubscriptionId, DateOnly.FromDateTime(item.ExpectedBillDateUtc)));
        var estimates = new List<SupplierSubscriptionExpectedCharge>();
        var alreadyRecorded = 0;
        var uncertain = 0;
        foreach (var agreement in agreements)
        {
            var date = FirstOccurrence(DateOnly.FromDateTime(agreement.NextExpectedBillDateUtc), first,
                agreement.Cadence, agreement.BillingDay);
            var end = agreement.EndDateUtc is DateTime last ? DateOnly.FromDateTime(last) : baseline.ThroughDate;
            while (date <= end && date <= baseline.ThroughDate)
            {
                var existing = byPeriod[(agreement.Id, date)];
                if (existing.Any(item => item.Status == SupplierSubscriptionMatchStatuses.Confirmed ||
                    item.MatchMethod == SupplierSubscriptionMatchMethods.ReceiptEvidence || payables.Contains(item.BillId)))
                    alreadyRecorded++;
                else if (existing.Any())
                    uncertain++;
                else
                    estimates.Add(new(agreement.Id, agreement.Name, agreement.Supplier, date, agreement.ExpectedAmount,
                        agreement.Currency, AsUtc(agreement.UpdatedUtc), AgreementPath(company, agreement.Id)));
                date = Occurrence(date, SupplierSubscriptionCadences.Months(agreement.Cadence), agreement.BillingDay);
            }
        }
        return new(estimates.OrderBy(item => item.ExpectedDate).ThenBy(item => item.Currency)
            .ThenBy(item => item.SubscriptionId).ToArray(), false, false, uncertain, alreadyRecorded, assumptions);
    }

    private static DateOnly FirstOccurrence(DateOnly next, DateOnly first, string cadence, int billingDay)
    {
        if (next >= first) return next;
        var period = SupplierSubscriptionCadences.Months(cadence);
        var months = (first.Year - next.Year) * 12 + first.Month - next.Month;
        var elapsed = months / period * period;
        var candidate = elapsed == 0 ? next : Occurrence(next, elapsed, billingDay);
        return candidate >= first ? candidate : Occurrence(candidate, period, billingDay);
    }

    private static DateOnly Occurrence(DateOnly date, int months, int billingDay)
    {
        var month = new DateOnly(date.Year, date.Month, 1).AddMonths(months);
        return month.AddDays(Math.Min(billingDay, DateTime.DaysInMonth(month.Year, month.Month)) - 1);
    }
}
