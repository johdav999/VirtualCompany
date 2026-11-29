using VirtualCompany.Application.Reporting;
using VirtualCompany.Shared.Charts;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

/// <summary>Checks retained chart evidence before it can be presented or exported.</summary>
public static class ReportChartValidation
{
    public static void Validate(ReportResult result)
    {
        if (result.Charts is not { Count: > 0 } charts) return;
        Require(charts.Count <= (result.ReportKey == "reporting.pack" ? 64 : 12));
        Require(charts.Select(x => x.Key).Distinct(StringComparer.Ordinal).Count() == charts.Count);
        foreach (var chart in charts)
        {
            Require(Text(chart.Key) && Text(chart.Title) && chart.Version == "1.0");
            Require(new[] { chart.XAxisLabel, chart.YAxisLabel, chart.Unit, chart.Currency, chart.Description }
                .All(value => value is null || value.Length <= 256));
            Require(chart.Kind is ChartKinds.Bar or ChartKinds.Pie or ChartKinds.Scatter or ChartKinds.Waterfall);
            Require(chart.Stacking is ChartStacking.None or ChartStacking.Normal or ChartStacking.Percent);
            Require(chart.Orientation is "vertical" or "horizontal");
            Require(chart.Kind == ChartKinds.Bar || chart.Stacking == ChartStacking.None);
            Require(chart.Series is { Count: > 0 and <= 8 });
            Require(chart.Kind is not (ChartKinds.Pie or ChartKinds.Waterfall) || chart.Series.Count == 1);
            Require(chart.Series.Select(x => x.Key).Distinct(StringComparer.Ordinal).Count() == chart.Series.Count);
            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var series in chart.Series)
            {
                Require(Text(series.Key) && Text(series.Name) && series.Points is { Count: > 0 and <= 200 });
                Require(series.Points.Select(x => x.Key).Distinct(StringComparer.Ordinal).Count() == series.Points.Count);
                decimal running = 0;
                var index = 0;
                foreach (var point in series.Points)
                {
                    Require(Text(point.Key) && Text(point.Label) && Bounded(point.Value) && Bounded(point.X));
                    Require(!labels.TryGetValue(point.Key, out var label) || label == point.Label);
                    labels[point.Key] = point.Label;
                    CheckSource(result, point.ValueSource, point.Value, chart.Currency);
                    if (chart.Kind == ChartKinds.Scatter)
                    {
                        Require(point.X.HasValue);
                        CheckSource(result, point.XSource, point.X, null);
                    }
                    else Require(point.X is null && point.XSource is null);
                    Require(chart.Kind == ChartKinds.Waterfall || !point.IsTotal);
                    if (chart.Kind == ChartKinds.Pie || chart.Stacking == ChartStacking.Percent) Require(point.Value is null or >= 0);
                    if (chart.Kind == ChartKinds.Waterfall)
                    {
                        Require(point.Value.HasValue);
                        if (point.IsTotal)
                        {
                            Require(index == 0 || point.Value == running);
                            if (index == 0) running = point.Value!.Value;
                        }
                        else running += point.Value!.Value;
                        Require(Bounded(running));
                    }
                    index++;
                }
            }
        }
    }

    private static void CheckSource(ReportResult result, ChartValueReference? reference, decimal? value, string? currency)
    {
        Require(reference is not null && reference.Multiplier is 1 or -1);
        var sections = result.Sections.Where(x => x.Key == reference!.SectionKey).ToArray();
        Require(sections.Length == 1);
        var section = sections[0];
        Require(section.Columns.Count(x => x.Key == reference!.ColumnKey) == 1);
        var rows = section.Rows.Where(x => x.Key == reference!.RowKey).ToArray();
        Require(rows.Length == 1 && rows[0].Cells.ContainsKey(reference!.ColumnKey));
        var cell = rows[0].Cells[reference!.ColumnKey];
        Require(Bounded(cell.Number) && value == cell.Number * reference.Multiplier);
        Require(currency is null || cell.Currency is null || string.Equals(currency, cell.Currency, StringComparison.Ordinal));
    }

    private static bool Text(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 256;
    private static bool Bounded(decimal? value) => value is null or >= -1_000_000_000_000_000m and <= 1_000_000_000_000_000m;
    private static void Require(bool condition)
    {
        if (!condition) throw new ReportingException("report_chart_contract", "A report chart has invalid or inconsistent retained evidence.");
    }
}
