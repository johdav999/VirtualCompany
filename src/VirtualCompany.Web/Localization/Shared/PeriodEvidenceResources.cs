using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Localization.Shared;

// Contributors persist invariant English evidence in historical snapshots. Translate only system-owned
// captions at display time. Caller-provided record titles, identities and notes stay with their source.
public static partial class PeriodEvidenceResources
{
    private static readonly ResourceManager Resources = new(typeof(PeriodEvidenceResources));
    private static CultureInfo Culture => CultureInfo.CurrentUICulture;
    private static bool HasTranslation => Culture.TwoLetterISOLanguageName is "sv" or "fr" or "es";

    public static string Text(string source) =>
        HasTranslation ? Resources.GetString(source == "unavailable" ? "StatusUnavailableLowercase" : source, Culture) ?? source : source;

    internal static string Format(string source, params object[] values) =>
        string.Format(Culture, Text(source), values);

    public static string MetricLabel(WeeklyWorkspaceMetricViewModel metric)
    {
        if (!HasTranslation) return metric.Label;
        var match = FinanceCurrencyMetric().Match(metric.Key);
        if (!match.Success) return Text(metric.Label);
        var template = match.Groups[1].Value switch
        {
            "cash" => "Cash at weekly cutoff · {0}",
            "due.invoice" => "Outstanding receivables due · {0}",
            _ => "Outstanding payables due · {0}"
        };
        return Format(template, match.Groups[2].Value);
    }

    public static string MonthlyMetricLabel(string key, string label) =>
        key.StartsWith("marketing.", StringComparison.Ordinal) && key != "marketing.outcomes" ? label : Text(label);

    // Marketing uses the channel owner's metric names for successful observations.
    public static string FactLabel(MonthlyWorkspaceSectionViewModel area, MonthlyWorkspaceFactViewModel fact) =>
        area.Lens == "marketing" && area.Status != "unavailable" ? fact.Label : Text(fact.Label);

    public static string FactValue(MonthlyWorkspaceSectionViewModel area, MonthlyWorkspaceFactViewModel fact)
    {
        if (!HasTranslation || area.Lens == "marketing" && area.Status != "unavailable") return fact.Value;
        if (area.Lens == "finance" && fact.Label == "Runway" && fact.Value.EndsWith(" days", StringComparison.Ordinal)
            && decimal.TryParse(fact.Value[..^5], NumberStyles.Number, CultureInfo.InvariantCulture, out var days))
            return Format("{0} days", days);
        if (area.Lens == "customers" && fact.Label == "SLA eligible sample")
        {
            var match = SlaCounts().Match(fact.Value);
            if (match.Success) return Format("{0} met / {1} eligible", match.Groups[1].Value, match.Groups[2].Value);
        }
        return Text(fact.Value);
    }

    [GeneratedRegex(@"^(\d+) met / (\d+) eligible$")]
    private static partial Regex SlaCounts();

    public static string WeekLabel(WeeklyWorkspacePeriodViewModel period) =>
        HasTranslation ? Format("{0:d MMM}–{1:d MMM yyyy}", period.WeekStart, period.WeekEnd) : period.Label;

    public static string ComparisonWeek(WeeklyWorkspacePeriodViewModel period)
    {
        if (!HasTranslation) return period.ComparisonLabel;
        var end = period.WeekEnd.AddDays(-7);
        if (period.IsWeekToDate)
        {
            if (!TimeZoneInfo.TryFindSystemTimeZoneById(period.Timezone, out var zone)) return period.ComparisonLabel;
            var utc = DateTime.SpecifyKind(period.ComparisonEndUtc, DateTimeKind.Utc);
            end = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone));
        }
        var format = period.IsWeekToDate ? "{0:d MMM}–{1:d MMM yyyy} (same elapsed local interval)" : "{0:d MMM}–{1:d MMM yyyy} (completed week)";
        return Format(format, period.WeekStart.AddDays(-7), end);
    }

    public static string Calendar(WeeklyWorkspaceViewModel workspace)
    {
        var period = workspace.Period;
        var first = period.WeekStartsOn;
        var last = (DayOfWeek)(((int)first + 6) % 7);
        const string template = "{0}–{1} calendar weeks in {2}; independent of fiscal-year boundaries. Activity uses [start, cutoff); balances use their disclosed observation/cutoff. Current risks are observed now, not reconstructed past states.";
        var original = string.Format(CultureInfo.InvariantCulture, template, first, last, period.Timezone);
        return HasTranslation && workspace.CalendarMeaning == original
            ? Format(template, Culture.DateTimeFormat.GetDayName(first), Culture.DateTimeFormat.GetDayName(last), period.Timezone)
            : workspace.CalendarMeaning;
    }

    public static string MonthLabel(MonthlyWorkspacePeriodViewModel period, bool comparison = false)
    {
        if (!HasTranslation || period.Year < 2 || period.Year > 9998 || period.Month is < 1 or > 12)
            return comparison ? period.ComparisonLabel : period.Label;
        var start = new DateOnly(period.Year, period.Month, 1);
        return comparison ? start.AddMonths(-1).ToString("MMMM yyyy", Culture)
            : Format("{0:d}–{1:d MMMM yyyy}", start.Day, start.AddMonths(1).AddDays(-1));
    }

    public static string Summary(string source, bool deterministic)
    {
        if (!HasTranslation || !deterministic) return source;
        var counts = CoverageCounts().Match(source);
        if (counts.Success) return Format("{0} of {1} sources current", counts.Groups[1].Value, counts.Groups[2].Value);
        var risks = RiskCount().Match(source);
        return risks.Success ? Format("{0} areas need a next-period commitment", risks.Groups[1].Value) : Text(source);
    }

    [GeneratedRegex(@"^finance\.(cash|due\.invoice|due\.bill)\.([A-Za-z]{3})$")]
    private static partial Regex FinanceCurrencyMetric();

    [GeneratedRegex(@"^(\d+) of (\d+) sources current$")]
    private static partial Regex CoverageCounts();

    [GeneratedRegex(@"^(\d+) (?:area needs|areas need) a next-period commitment$")]
    private static partial Regex RiskCount();
}

