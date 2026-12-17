using System.Globalization;
using System.Text.RegularExpressions;
using VirtualCompany.Web.Localization.Formatting;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Localization.Shared;

internal static partial class DashboardPriorityPresentation
{
    public static DashboardPriorityItem Recorded(
        TodayWorkspacePriorityViewModel item, DateTime asOfUtc, string? href, Func<Task> onOpen,
        string? linkLabel = null) =>
        new(item.Key, item.Lens, Title(item),
            Evidence(item.WhyItMatters), href, Status(item, asOfUtc),
            PeriodEvidenceResources.Text(item.RequiredHumanAction), item.VisibilityReason,
            item.ResponsiblePerson, item.WorkingAgent, item.DueUtc, item.ObservedAtUtc, item.Freshness, onOpen, linkLabel);

    public static string MetricValue(TodayWorkspaceMetricViewModel metric, IMoneyFormatter money) => metric switch
    {
        { Key: "finance.cash_balance", Value: decimal value, Unit: { Length: 3 } currency } =>
            money.Format(value, currency),
        { Key: "finance.runway_days", Value: decimal days } =>
            PeriodEvidenceResources.Format("{0} days", days),
        { Unit: "count", Value: decimal count } => count.ToString("N0", CultureInfo.CurrentCulture),
        _ => PeriodEvidenceResources.Text(metric.DisplayValue)
    };

    public static string ReviewSource(TodayWorkspacePriorityViewModel item)
    {
        var path = item.DeepLink.Split('?', '#')[0];
        if (item.EvidenceSourceType != "finance_insight" || path != "/finance" ||
            item.EvidenceSourceId?.Split('|', 2)[0] != "near_term_liquidity_pressure")
            return item.DeepLink;

        var evidence = NearTermPayables().Match(item.WhyItMatters);
        return DashboardRoutes.WithQuery("/finance/cash-forecast",
            ("horizonDays", evidence.Success ? evidence.Groups[2].Value : null));
    }

    public static string LensForMetric(string? key) => key?.Split('.', 2)[0] switch
    {
        "finance" => "finance",
        "sales" => "sales",
        "marketing" => "marketing",
        "customers" or "support" => "customers",
        _ => "company"
    };

    public static string Evidence(string source)
    {
        if (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "sv")
            return PeriodEvidenceResources.Text(source);

        var due = NearTermPayables().Match(source);
        if (due.Success && ReadAmount(due.Groups[1].Value, out var amount))
            return PeriodEvidenceResources.Format("{0:N2} overdue or due within {1} days.", amount, due.Groups[2].Value);

        var trend = RevenueDecline().Match(source);
        if (trend.Success && ReadAmount(trend.Groups[1].Value, out var delta))
            return PeriodEvidenceResources.Format("Revenue fell by {0:N2} compared with the previous {1} days.", delta, trend.Groups[2].Value);

        var expense = ExpenseConcentration().Match(source);
        if (expense.Success && ReadAmount(expense.Groups[2].Value, out var cost))
            return PeriodEvidenceResources.Format("{0} accounted for the largest expense, {1:N2}, over {2} days.",
                PeriodEvidenceResources.Text(expense.Groups[1].Value), cost, expense.Groups[3].Value);

        var deal = SalesOpportunity().Match(source);
        if (deal.Success && ReadAmount(deal.Groups[2].Value, out var value))
            return PeriodEvidenceResources.Format("Opportunity stage: {0}. Value: {1:N2} {2}.",
                PeriodEvidenceResources.Text(deal.Groups[1].Value), value, deal.Groups[3].Value);

        var content = MarketingContent().Match(source);
        if (content.Success)
            return PeriodEvidenceResources.Format("{0} content for {1} is incomplete.",
                PeriodEvidenceResources.Text(content.Groups[1].Value), content.Groups[2].Value);

        var experiment = MarketingExperiment().Match(source);
        if (experiment.Success)
            return PeriodEvidenceResources.Format("The experiment for {0} is approaching review.",
                PeriodEvidenceResources.Text(experiment.Groups[1].Value));

        const string supportPrefix = "This matters because ";
        if (source.StartsWith(supportPrefix, StringComparison.Ordinal))
        {
            var reasons = source[supportPrefix.Length..].TrimEnd('.').Split(" and ", StringSplitOptions.RemoveEmptyEntries);
            return string.Join(" ", reasons.Select(PeriodEvidenceResources.Text));
        }

        return PeriodEvidenceResources.Text(source);
    }

    private static string Title(TodayWorkspacePriorityViewModel item)
    {
        var ending = item.EvidenceSourceType switch
        {
            "sales_deal" => (" needs attention", "{0} needs attention"),
            "marketing_content_brief" => (" is due soon", "{0} is due soon"),
            "marketing_experiment" => (" is ready for review", "{0} is ready for review"),
            "marketing_campaign" when item.Key.StartsWith("marketing-launch:", StringComparison.Ordinal) =>
                (": launch review", "{0}: launch review"),
            "marketing_campaign" when item.Key.StartsWith("marketing-spend:", StringComparison.Ordinal) =>
                (": budget review", "{0}: budget review"),
            "marketing_campaign" => (": attribution gap", "{0}: attribution gap"),
            _ => (string.Empty, string.Empty)
        };
        return ending.Item1.Length > 0 && item.WhatHappened.EndsWith(ending.Item1, StringComparison.Ordinal)
            ? PeriodEvidenceResources.Format(ending.Item2, item.WhatHappened[..^ending.Item1.Length])
            : PeriodEvidenceResources.Text(item.WhatHappened);
    }

    private static string? Status(TodayWorkspacePriorityViewModel item, DateTime asOfUtc) =>
        item.DecisionRequired ? "decision" :
        item.DueUtc is { } due && due < asOfUtc ? "overdue" :
        item.SourceState?.Trim().ToLowerInvariant() switch
        {
            "critical" or "breached" => "critical",
            "high" => "high",
            "medium" or "warning" or "attention" => "medium",
            "low" => "low",
            _ => item.Freshness == "stale" ? "stale" : null
        };

    private static bool ReadAmount(string text, out decimal amount) =>
        decimal.TryParse(text.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out amount);

    [GeneratedRegex(@"^(\d+[.,]\d{2}) is overdue or due inside the next (\d+) days\.$")]
    private static partial Regex NearTermPayables();

    [GeneratedRegex(@"^Revenue declined by (\d+[.,]\d{2}) versus the prior (\d+) day comparison window\.$")]
    private static partial Regex RevenueDecline();

    [GeneratedRegex(@"^(.+?) is the largest expense driver at (\d+[.,]\d{2}) across the latest (\d+) day window\.$")]
    private static partial Regex ExpenseConcentration();

    [GeneratedRegex(@"^This (.+?) opportunity is worth (-?\d+(?:[.,]\d{1,2})?) ([A-Z]{3})\.$")]
    private static partial Regex SalesOpportunity();

    [GeneratedRegex(@"^The (.+?) content for (.+) is not complete\.$")]
    private static partial Regex MarketingContent();

    [GeneratedRegex(@"^The (.+?) experiment reaches its review date soon\.$")]
    private static partial Regex MarketingExperiment();
}
