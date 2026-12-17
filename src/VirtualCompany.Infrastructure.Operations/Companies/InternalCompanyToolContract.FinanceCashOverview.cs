using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class InternalCompanyToolContract
{
    private static readonly JsonSerializerOptions CashOverviewJson = new(JsonSerializerDefaults.Web);
    private readonly IFinanceOperationalReportService? _operationalReports;
    private readonly ITreasuryWorkspaceQueryService? _treasuryWorkspace;
    private readonly TimeProvider _cashOverviewTime;

    private async Task<InternalToolExecutionResponse> ExecuteFinanceCashOverviewAsync(
        InternalToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!EnsureAction(request, ToolActionType.Read, out var failure))
            return failure;

        var swedish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv";
        string Text(string en, string sv) => swedish ? sv : en;
        if (_operationalReports is null)
            return Failed("finance_cash_evidence_unavailable", Text("Cash forecast evidence is unavailable.",
                "Underlag för likviditetsprognosen är inte tillgängligt."));

        var dailyBrief = request.ToolName == FinanceCashOverviewAgentToolIds.ReadDailyBrief;
        var observedAtUtc = _cashOverviewTime.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(observedAtUtc);
        var asOfDate = today;
        if (request.Payload.GetValueOrDefault("asOfDate") is { } asOfNode &&
            (!TryCashDate(asOfNode, out asOfDate) || asOfDate > today))
            return Failed("finance_cash_invalid_cutoff", Text("Choose a cutoff date through today in UTC (YYYY-MM-DD).",
                "Välj ett brytdatum fram till och med idag i UTC (ÅÅÅÅ-MM-DD)."));

        var horizonDays = dailyBrief ? 14 : 30;
        if (request.Payload.GetValueOrDefault("horizonDays") is { } horizonNode &&
            (horizonNode is not JsonValue horizonValue || !horizonValue.TryGetValue<int>(out horizonDays) || horizonDays is < 1 or > 30))
            return Failed("finance_cash_invalid_horizon", Text("Choose a forecast horizon from 1 to 30 days.",
                "Välj en prognosperiod på 1–30 dagar."));

        string? currency = null;
        if (request.Payload.GetValueOrDefault("currency") is { } currencyNode)
        {
            currency = currencyNode is JsonValue currencyValue && currencyValue.TryGetValue<string>(out var code)
                ? code.Trim().ToUpperInvariant() : null;
            if (currency is null || currency.Length != 3 || !currency.All(char.IsAsciiLetter))
                return Failed("finance_cash_invalid_currency", Text("Choose a three-letter currency code.",
                    "Välj en valutakod med tre bokstäver."));
        }

        var adjustments = new List<FinanceCashOverviewProjection.ScenarioAdjustment>();
        if (request.Payload.GetValueOrDefault("scenario") is { } scenario)
        {
            if (dailyBrief || currency is null || scenario is not JsonArray changes || changes.Count is < 1 or > 10)
                return Failed("finance_cash_invalid_scenario", Text("Choose one currency and provide up to 10 hypothetical cash adjustments for a forecast.",
                    "Välj en valuta och ange högst tio hypotetiska likviditetsjusteringar för prognosen."));

            foreach (var change in changes)
            {
                if (change is not JsonObject row || !TryCashDate(row["date"], out var date) || date <= asOfDate ||
                    date > asOfDate.AddDays(horizonDays) ||
                    row["amount"] is not JsonValue amountValue || !amountValue.TryGetValue<decimal>(out var amount) ||
                    amount == 0m || amount is < -1_000_000_000_000m or > 1_000_000_000_000m ||
                    row["description"] is { } description && (description is not JsonValue labelValue ||
                        !labelValue.TryGetValue<string>(out var label) || label.Length > 140))
                    return Failed("finance_cash_invalid_adjustment", Text("Each adjustment needs a date within the forecast and a non-zero signed amount. Descriptions can have up to 140 characters.",
                        "Varje justering behöver ett datum inom prognosperioden och ett positivt eller negativt belopp. Beskrivningar får innehålla högst 140 tecken."));

                adjustments.Add(new(date, amount, (row["description"] as JsonValue)?.GetValue<string>()?.Trim()));
            }
        }

        FinanceOperationalReportDto report;
        try
        {
            report = await _operationalReports.GetAsync(new(request.CompanyId, asOfDate, horizonDays, currency), cancellationToken);
        }
        catch (ArgumentException)
        {
            return Failed("finance_cash_report_unavailable", Text("The forecast could not be calculated for that scope. Narrow the request by currency and try again.",
                "Prognosen kunde inte beräknas för urvalet. Begränsa begäran till en valuta och försök igen."));
        }

        if (report.Totals.Count > 20)
            return Failed("finance_cash_currency_scope_too_broad", Text("More than 20 currencies are in scope. Choose a currency for this request.",
                "Urvalet omfattar fler än 20 valutor. Välj en valuta för begäran."));

        // Treasury work is current. Do not mix it into historical briefs.
        TreasuryWorkspaceDto? work = dailyBrief && asOfDate == today && _treasuryWorkspace is not null
            ? await _treasuryWorkspace.GetAsync(new(request.CompanyId, observedAtUtc,
                horizonDays, ExceptionLimit: 12, TaskLimit: 20), cancellationToken)
            : null;
        SupplierSubscriptionChargeProjection? subscriptionForecast = null;
        if (!dailyBrief && _financeSubscriptions is not null)
        {
            try
            {
                subscriptionForecast = await _financeSubscriptions.ProjectExpectedChargesAsync(report, null, cancellationToken);
            }
            catch (DbException)
            {
                subscriptionForecast = new([], true, false, 0, 0, Text(
                    "Subscription evidence is temporarily unavailable. The booked cash forecast is available.",
                    "Abonnemangsunderlaget är tillfälligt otillgängligt. Likviditetsprognosen för bokförda poster är tillgänglig."));
            }
        }
        var result = FinanceCashOverviewProjection.Project(report, work, adjustments, dailyBrief, swedish, subscriptionForecast);
        if (result.Forecasts.Count > 20)
            return Failed("finance_cash_currency_scope_too_broad", Text("More than 20 currencies are in scope. Choose a currency for this request.",
                "Urvalet omfattar fler än 20 valutor. Välj en valuta för begäran."));
        if (dailyBrief && asOfDate == today && _financeFollowUpDb is not null)
            result = result with { Items = await ResolveOverviewFollowUpsAsync(request.CompanyId, result.Items, cancellationToken) };
        return InternalToolExecutionResponse.Succeeded(dailyBrief
            ? Text("Finance priorities and cash evidence were reviewed.", "Ekonomiprioriteringar och likviditetsunderlag har granskats.")
            : Text("Cash forecast and assumptions are ready to review.", "Likviditetsprognosen och antagandena är klara för granskning."),
            new() { ["result"] = JsonSerializer.SerializeToNode(result, CashOverviewJson) },
            Metadata(request, dailyBrief ? "finance_overview" : "finance_cash_forecast"));
    }

    private static bool TryCashDate(JsonNode? node, out DateOnly date)
    {
        date = default;
        return node is JsonValue value && value.TryGetValue<string>(out var text) &&
            DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }
}
