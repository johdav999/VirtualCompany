using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Companies;

internal static class FinanceCashOverviewChatReply
{
    private static readonly JsonSerializerOptions ReadOptions = new(JsonSerializerDefaults.Web);

    internal static string? TryRender(ToolExecutionAttempt? attempt, bool swedish)
    {
        if (attempt is not { Status: ToolExecutionStatus.Executed, Scope: "finance" } ||
            attempt.ToolName is not (FinanceCashOverviewAgentToolIds.ReadDailyBrief or FinanceCashOverviewAgentToolIds.ReadCashForecast) ||
            attempt.ResultPayload.GetValueOrDefault("payload") is not JsonObject payload ||
            (payload["data"] ?? payload) is not JsonObject data || data["result"] is not JsonObject result)
            return null;

        try
        {
            var evidence = result.Deserialize<FinanceCashOverviewProjection.Result>(ReadOptions);
            return evidence is null || evidence.CompanyId != attempt.CompanyId ? null :
                Render(evidence, attempt.ToolName == FinanceCashOverviewAgentToolIds.ReadDailyBrief, swedish);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static string Render(FinanceCashOverviewProjection.Result result, bool dailyBrief, bool swedish)
    {
        var culture = CultureInfo.GetCultureInfo(swedish ? "sv-SE" : "en-US");
        string Text(string en, string sv) => swedish ? sv : en;
        string Money(string currency, decimal amount) => $"{PlainText(currency, 3)} {amount.ToString("N2", culture)}";
        const int currencyLimit = 5;
        const int itemLimit = 6;
        var reply = new StringBuilder(dailyBrief
            ? Text("**Daily finance brief**", "**Daglig ekonomiöversikt**")
            : Text("**Cash forecast**", "**Likviditetsprognos**"));
        reply.Append("\n\n").Append(Text("UTC cutoff", "Brytdatum i UTC")).Append(' ')
            .Append(result.AsOfDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .Append(" · ").Append(Text("Forecast through", "Prognos till och med")).Append(' ')
            .Append(result.ThroughDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).AppendLine();

        foreach (var forecast in result.Forecasts.Take(currencyLimit))
        {
            reply.Append("\n- **").Append(PlainText(forecast.Currency, 3)).Append("** · ");
            if (forecast.AvailableCash is decimal opening && forecast.ProjectedCash is decimal projected)
            {
                reply.Append(Text("Available cash", "Tillgänglig likviditet")).Append(' ').Append(Money(forecast.Currency, opening))
                    .Append(" · ").Append(Text("Projected ending cash", "Beräknad utgående likviditet")).Append(' ')
                    .Append(Money(forecast.Currency, projected)).Append('.');
                if (forecast.FirstShortfallDate is DateOnly shortfall)
                    reply.Append(' ').Append(Text("First shortfall", "Första underskott")).Append(' ')
                        .Append(shortfall.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('.');
                if (forecast.CashEvidenceState != "retained_at_cutoff")
                    reply.Append(' ').Append(Text("Starting balance evidence is old or undated.", "Underlaget för ingående saldo är äldre eller saknar datum."));
                if (forecast.ScenarioEndingCash is decimal hypothetical)
                {
                    reply.Append(' ').Append(Text("Hypothetical ending cash", "Hypotetisk utgående likviditet"))
                        .Append(' ').Append(Money(forecast.Currency, hypothetical)).Append('.');
                    if (forecast.FirstScenarioShortfallDate is DateOnly scenarioShortfall)
                        reply.Append(' ').Append(Text("Hypothetical first shortfall", "Första hypotetiska underskott"))
                            .Append(' ').Append(scenarioShortfall.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('.');
                }
            }
            else
            {
                reply.Append(Text("A starting balance is missing. Expected receipts", "Ingående saldo saknas. Förväntade inbetalningar"))
                    .Append(' ').Append(Money(forecast.Currency, forecast.ExpectedInflows)).Append(" · ")
                    .Append(Text("Expected payments", "Förväntade utbetalningar")).Append(' ')
                    .Append(Money(forecast.Currency, forecast.ExpectedOutflows)).Append('.');
            }
        }
        if (result.Forecasts.Count > currencyLimit)
            reply.Append("\n\n").Append(Text("The linked forecast shows all currencies in scope.", "Den länkade prognosen visar samtliga valutor i urvalet."));

        if (result.SubscriptionForecast is { } subscriptionForecast &&
            (subscriptionForecast.Items.Count > 0 || subscriptionForecast.IsTruncated || subscriptionForecast.HistoricalCutoff ||
                subscriptionForecast.UncertainMatchCount > 0 || subscriptionForecast.AlreadyRecordedCount > 0))
        {
            reply.Append("\n\n").Append(Text("**Expected subscription charges**", "**Förväntade abonnemangsavgifter**"));
            foreach (var forecast in result.Forecasts.Where(item => item.EstimatedSubscriptionOutflows > 0m).Take(currencyLimit))
            {
                reply.Append("\n- ").Append(Money(forecast.Currency, forecast.EstimatedSubscriptionOutflows))
                    .Append(" · ").Append(Text("Estimated charges", "Uppskattade avgifter"));
                if (forecast.SubscriptionAdjustedEndingCash is decimal adjusted)
                    reply.Append(" · ").Append(Text("Ending cash including estimates", "Utgående likviditet inklusive uppskattning"))
                        .Append(' ').Append(Money(forecast.Currency, adjusted));
            }
            foreach (var item in subscriptionForecast.Items.Take(4))
            {
                reply.Append("\n- ").Append(item.ExpectedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                    .Append(" · ").Append(PlainText(item.Agreement, 80)).Append(" · ").Append(Money(item.Currency, item.Amount));
                if (IsCompanyLink(item.Path, result.CompanyId))
                    reply.Append(" [").Append(Text("Open agreement", "Öppna avtal")).Append("](").Append(item.Path).Append(')');
            }
            if (subscriptionForecast.UncertainMatchCount > 0)
                reply.Append("\n\n").Append(Text("Some charges need bill matching review.", "Vissa avgifter behöver granskas mot fakturor."));
            reply.Append("\n\n").Append(subscriptionForecast.Assumptions);
        }

        if (result.HypotheticalAdjustments.Count > 0 && result.Forecasts is [var scenarioCurrency])
        {
            reply.Append("\n\n").Append(Text("**Hypothetical cash changes**", "**Hypotetiska likviditetsändringar**"));
            if (scenarioCurrency.AvailableCash is null)
                reply.Append("\n\n").Append(Text("The hypothetical ending balance needs a verified starting balance.",
                    "Den hypotetiska utgående likviditeten kräver ett verifierat ingående saldo."));
            foreach (var adjustment in result.HypotheticalAdjustments.Take(3))
            {
                reply.Append("\n- ").Append(adjustment.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                    .Append(" · ").Append(Money(scenarioCurrency.Currency, adjustment.Amount));
                if (!string.IsNullOrWhiteSpace(adjustment.Description))
                    reply.Append(" · ").Append(PlainText(adjustment.Description, 75));
            }
            if (result.HypotheticalAdjustments.Count > 3)
                reply.Append("\n\n").Append(Text("The scenario includes additional changes.", "Scenariot omfattar fler justeringar."));
        }

        foreach (var item in result.Items.Take(itemLimit))
        {
            reply.Append("\n\n").Append(item.Rank).Append(". **").Append(PlainText(item.Title, 95)).Append("**");
            if (item.Currency is { } currency && item.Amount is decimal amount)
                reply.Append(" · ").Append(Money(currency, amount));
            if (item.DueUtc is DateTime due)
                reply.Append(" · ").Append(Text("Due", "Förfaller")).Append(' ').Append(due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(item.Owner))
                reply.Append(" · ").Append(Text("Owner", "Ansvarig")).Append(' ').Append(PlainText(item.Owner, 65));
            reply.Append("\n   ").Append(PlainText(item.Explanation, 140)).Append(' ').Append(PlainText(item.NextAction, 110));
            if (IsCompanyLink(item.NavigationTarget, result.CompanyId))
                reply.Append(" [").Append(Text("Open record", "Öppna post")).Append("](").Append(item.NavigationTarget).Append(')');
            if (item.FollowUpHref is { } followUp && IsCompanyLink(followUp, result.CompanyId))
                reply.Append(" [").Append(Text("Open follow-up", "Öppna uppföljning")).Append("](").Append(followUp).Append(')');
        }
        if (result.Items.Count > itemLimit)
            reply.Append("\n\n").Append(Text("Showing the highest-priority items.", "Visar posterna med högst prioritet."));

        if (result.CoverageGaps.Count > 0)
            reply.Append("\n\n").Append(Text("Some finance evidence is incomplete. See the forecast’s coverage notes.",
                "Delar av ekonomiunderlaget saknas. Se prognosens kommentarer om täckning."));
        if (result.WorkCoverageIncomplete)
            reply.Append("\n\n").Append(Text("The list of blocked work is incomplete for this cutoff.",
                "Listan över blockerade uppgifter är inte fullständig för detta brytdatum."));
        reply.Append("\n\n").Append(result.ForecastAssumptions);
        if (IsCompanyLink(result.ForecastHref, result.CompanyId))
            reply.Append("\n\n[").Append(Text("Open cash forecast", "Öppna likviditetsprognos")).Append("](").Append(result.ForecastHref).Append(')');
        return reply.ToString();
    }

    private static string PlainText(string value, int maxLength) => new(value.Trim().Take(maxLength)
        .Select(character => char.IsControl(character) || character is '*' or '[' or ']' or '`' or '<' or '>' or '\\' ? ' ' : character)
        .ToArray());

    internal static bool IsCompanyLink(string value, Guid companyId)
    {
        if (!value.StartsWith('/') || value.StartsWith("//", StringComparison.Ordinal) ||
            value.Any(character => char.IsWhiteSpace(character) || character is '(' or ')' or '\\'))
            return false;
        var queryStart = value.IndexOf('?');
        return queryStart >= 0 && QueryHelpers.ParseQuery(value[queryStart..]).TryGetValue("companyId", out var ids) &&
            ids.Count == 1 && Guid.TryParse(ids[0], out var linkedCompanyId) && linkedCompanyId == companyId;
    }
}
