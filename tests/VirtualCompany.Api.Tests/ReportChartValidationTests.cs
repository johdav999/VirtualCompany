using System.Text.Json;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Infrastructure.Operations.Reporting;
using VirtualCompany.Shared.Charts;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Api.Tests;

public sealed class ReportChartValidationTests
{
    [Fact]
    public void Legacy_results_without_charts_remain_readable()
    {
        var original = ReportRendererTests.Run().Result!;
        var json = JsonSerializer.Serialize(original, new JsonSerializerOptions
            { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
        Assert.DoesNotContain("Charts", json);
        var restored = JsonSerializer.Deserialize<ReportResult>(json)!;
        Assert.Null(restored.Charts);
        ReportChartValidation.Validate(restored);
    }

    [Fact]
    public void Waterfall_handles_negative_opening_cross_zero_and_subtotals()
    {
        var result = Result(ChartKinds.Waterfall, [-10, 30, 20, -40, -20], [true, false, true, false, true]);
        ReportChartValidation.Validate(result);
        // A total that agrees with a cell but not the accumulated deltas is still invalid.
        var invalid = Result(ChartKinds.Waterfall, [-10, 30, 21], [true, false, true]);
        Assert.Throws<ReportingException>(() => ReportChartValidation.Validate(invalid));
    }

    [Fact]
    public void Invented_coordinates_and_missing_evidence_are_rejected()
    {
        var result = Result(ChartKinds.Bar, [10]);
        var chart = result.Charts![0];
        var series = chart.Series[0];
        foreach (var point in new[]
        {
            series.Points[0] with { Value = 11 },
            series.Points[0] with { ValueSource = null },
            series.Points[0] with { ValueSource = new("values", "missing", "amount") },
            series.Points[0] with { ValueSource = new("values", "0", "amount", 2) }
        })
            Assert.Throws<ReportingException>(() => ReportChartValidation.Validate(result with
                { Charts = [chart with { Series = [series with { Points = [point] }] }] }));
    }

    [Fact]
    public void Sign_reversal_is_explicit_and_missing_values_are_preserved()
    {
        var result = Result(ChartKinds.Bar, [10, null]);
        var chart = result.Charts![0];
        var series = chart.Series[0];
        var point = series.Points[0] with { Value = -10, ValueSource = series.Points[0].ValueSource! with { Multiplier = -1 } };
        ReportChartValidation.Validate(result with { Charts = [chart with { Series = [series with { Points = [point, series.Points[1]] }] }] });
        Assert.Null(series.Points[1].Value);
    }

    [Fact]
    public void Invalid_pie_currency_and_series_modes_are_rejected()
    {
        Assert.Throws<ReportingException>(() => ReportChartValidation.Validate(Result(ChartKinds.Pie, [-1])));
        var result = Result(ChartKinds.Bar, [10]);
        var chart = result.Charts![0];
        Assert.Throws<ReportingException>(() => ReportChartValidation.Validate(result with { Charts = [chart with { Currency = "EUR" }] }));
        Assert.Throws<ReportingException>(() => ReportChartValidation.Validate(result with { Charts = [chart with { Kind = "javascript" }] }));
        Assert.Throws<ReportingException>(() => ReportChartValidation.Validate(result with { Charts = [chart with { Stacking = "unknown" }] }));
    }

    [Fact]
    public void Scatter_requires_both_numeric_coordinates_to_have_evidence()
    {
        var result = Result(ChartKinds.Scatter, [10]);
        var chart = result.Charts![0];
        var series = chart.Series[0];
        var point = series.Points[0];
        Assert.Throws<ReportingException>(() => ReportChartValidation.Validate(result));
        ReportChartValidation.Validate(result with { Charts = [chart with { Series = [series with
            { Points = [point with { X = 10, XSource = point.ValueSource }] }] }] });
    }

    private static ReportResult Result(string kind, decimal?[] values, bool[]? totals = null)
    {
        var rows = values.Select((value, index) => new ReportRow(index.ToString(),
            new Dictionary<string, ReportCell> { ["amount"] = new(Number: value, Currency: "SEK") })).ToArray();
        var points = values.Select((value, index) => new ChartPoint(index.ToString(), $"Value {index}", value,
            ValueSource: new("values", index.ToString(), "amount"), IsTotal: totals?[index] ?? false)).ToArray();
        return ReportRendererTests.Run().Result! with
        {
            Sections = [new("values", "Values", [new("amount", "Amount", "number")], rows)],
            Charts = [new("chart", "Chart", kind, [new("series", "Series", points)], Currency: "SEK")]
        };
    }
}
