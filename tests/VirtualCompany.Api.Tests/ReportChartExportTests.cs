using System.Globalization;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;
using Microsoft.Extensions.Configuration;
using UglyToad.PdfPig;
using VirtualCompany.Infrastructure.Operations.Reporting;
using VirtualCompany.Shared.Charts;
using VirtualCompany.Shared.Reporting;
using Xunit;
using C = DocumentFormat.OpenXml.Drawing.Charts;

namespace VirtualCompany.Api.Tests;

public sealed class ReportChartExportTests
{
    [Fact]
    public void Excel_contains_editable_chart_parts_and_preserves_gaps_and_literal_labels()
    {
        using var stream = new MemoryStream(new ReportXlsxRenderer().Render(Run()).Content);
        using var book = SpreadsheetDocument.Open(stream, false);
        Assert.Empty(new OpenXmlValidator().Validate(book));
        var parts = book.WorkbookPart!.WorksheetParts.SelectMany(p => p.DrawingsPart?.ChartParts ?? []).ToArray();
        Assert.Equal(7, parts.Length);
        Assert.Equal(5, parts.Count(p => p.ChartSpace.Descendants<C.BarChart>().Any()));
        Assert.Single(parts.Where(p => p.ChartSpace.Descendants<C.PieChart>().Any()));
        Assert.Single(parts.Where(p => p.ChartSpace.Descendants<C.ScatterChart>().Any()));
        Assert.Contains(parts, p => p.ChartSpace.Descendants<C.BarGrouping>().Any(g => g.Val?.Value == C.BarGroupingValues.PercentStacked));
        Assert.All(parts.SelectMany(p => p.ChartSpace.Descendants<C.Formula>()), formula => Assert.StartsWith("'Chart data ", formula.Text));
        var data = Sheet(book, "Chart data 1");
        Assert.Equal(" =HYPERLINK(\"unsafe\")", data.Worksheet.Descendants<Cell>().Single(c => c.CellReference == "A2").InnerText);
        Assert.Null(data.Worksheet.Descendants<Cell>().Single(c => c.CellReference == "B3").CellValue);
        Assert.DoesNotContain(data.Worksheet.Descendants<Cell>(), c => c.CellFormula is not null);
        var category = parts[0].ChartSpace.Descendants<C.StringCache>().First();
        Assert.Equal("Missing", category.Descendants<C.StringPoint>().Last().InnerText);
        Assert.Single(parts[0].ChartSpace.Descendants<C.NumberingCache>().First().Elements<C.NumericPoint>());
        var grouped = Sheet(book, "Chart data 2");
        Assert.Equal("90", grouped.Worksheet.Descendants<Cell>().Single(c => c.CellReference == "C2").CellValue!.Text);
        Assert.Equal("80", grouped.Worksheet.Descendants<Cell>().Single(c => c.CellReference == "C3").CellValue!.Text);
    }

    [Fact]
    public void Excel_percent_chart_requires_complete_categories_and_keeps_raw_missing_data()
    {
        var chart = new ChartDefinition("percent", "Incomplete percentage", "bar",
            [new("one", "One", [new("a", "Jan", 100), new("b", "Feb", 150)]), new("two", "Two", [new("a", "Jan", null), new("b", "Feb", 50)])], Stacking: "percent");
        using var stream = new MemoryStream(new ReportXlsxRenderer().Render(Run([chart])).Content);
        using var book = SpreadsheetDocument.Open(stream, false);
        Assert.Empty(new OpenXmlValidator().Validate(book));
        var cells = Sheet(book, "Chart data 1").Worksheet.Descendants<Cell>().ToDictionary(c => c.CellReference!.Value!);
        Assert.Equal("100", cells["B2"].CellValue!.Text);
        Assert.Null(cells["C2"].CellValue);
        Assert.Equal("#N/A", cells["D2"].CellValue!.Text);
        Assert.Equal("#N/A", cells["E2"].CellValue!.Text);
        Assert.Contains("COUNT($B2:$C2)=2", cells["D2"].CellFormula!.Text);
        var part = book.WorkbookPart!.WorksheetParts.SelectMany(p => p.DrawingsPart?.ChartParts ?? []).Single();
        Assert.All(part.ChartSpace!.Descendants<C.NumberingCache>(), cache => Assert.Equal(1U, Assert.Single(cache.Elements<C.NumericPoint>()).Index!.Value));
    }

    [Fact]
    public void Excel_waterfall_formulas_cover_negative_balances_crossing_zero_and_subtotals()
    {
        using var stream = new MemoryStream(new ReportXlsxRenderer().Render(Run()).Content);
        using var book = SpreadsheetDocument.Open(stream, false);
        var sheet = Sheet(book, "Chart data 7");
        decimal Value(string cell) => decimal.Parse(sheet.Worksheet.Descendants<Cell>().Single(c => c.CellReference == cell).CellValue!.Text, CultureInfo.InvariantCulture);
        Assert.Equal(-100, Value("E2"));
        Assert.Equal(50, Value("E3"));
        Assert.Equal(-30, Value("E4"));
        Assert.Equal(-30, Value("E5"));
        Assert.Equal(50, Value("H3")); // increase above zero
        Assert.Equal(-100, Value("J3")); // increase below zero
        Assert.Equal(50, Value("I4")); // decrease above zero
        Assert.Equal(-30, Value("K4")); // decrease below zero
        Assert.Equal(-30, Value("M5")); // total does not add another delta
        Assert.Equal("IF(C3=1,B3,D3+B3)", sheet.Worksheet.Descendants<Cell>().Single(c => c.CellReference == "E3").CellFormula!.Text);
        Assert.Equal("IF(C5=1,0,E4)", sheet.Worksheet.Descendants<Cell>().Single(c => c.CellReference == "D5").CellFormula!.Text);
    }

    [Fact]
    public async Task Real_offline_renderer_exports_every_chart_kind_to_pdf_with_selectable_source_data()
    {
        var configuration = new ConfigurationBuilder().Build();
        using var charts = new EChartsImageRenderer(configuration);
        var run = Run();
        var download = await new ReportPdfRenderer(configuration, charts).RenderAsync(run, CancellationToken.None);
        var evidencePath = Environment.GetEnvironmentVariable("REPORT_CHART_EVIDENCE_PATH");
        if (!string.IsNullOrWhiteSpace(evidencePath))
        {
            Directory.CreateDirectory(evidencePath);
            await File.WriteAllBytesAsync(Path.Combine(evidencePath, "report-charts.pdf"), download.Content);
            await File.WriteAllBytesAsync(Path.Combine(evidencePath, "report-charts.xlsx"), new ReportXlsxRenderer().Render(run).Content);
            foreach (var chart in run.Result!.Charts!)
            {
                var image = await charts.RenderAsync(chart, 1200, 720, CancellationToken.None);
                await File.WriteAllBytesAsync(Path.Combine(evidencePath, chart.Key + ".png"), image.Png);
            }
        }
        using var pdf = PdfDocument.Open(download.Content);
        Assert.Equal(7, pdf.GetPages().Sum(p => p.NumberOfImages));
        var text = string.Join(" ", pdf.GetPages().Select(p => p.Text));
        Assert.Contains("Årsrapport", text);
        Assert.Contains("Unavailable", text);
        Assert.Contains("Crossing zero", text);
        Assert.Contains("source-42", text);
        Assert.Contains("retained-evidence-checksum", text);
    }

    [Fact]
    public async Task Missing_node_and_cancellation_are_explicit_and_never_return_partial_exports()
    {
        using var renderer = new EChartsImageRenderer(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Reporting:Charts:NodePath"] = "missing-report-node-runtime" }).Build());
        var exception = await Assert.ThrowsAsync<VirtualCompany.Application.Reporting.ReportingException>(() => renderer.RenderAsync(Charts()[0], 1200, 720, CancellationToken.None));
        Assert.DoesNotContain("unsafe", exception.Message);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => renderer.RenderAsync(Charts()[0], 1200, 720, cancelled.Token));
    }

    private static WorksheetPart Sheet(SpreadsheetDocument book, string name) => (WorksheetPart)book.WorkbookPart!.GetPartById(book.WorkbookPart.Workbook.Sheets!.Elements<Sheet>().Single(s => s.Name == name).Id!);

    internal static ChartDefinition[] Charts()
    {
        var bar = new ChartDefinition("bar", "Årsrapport revenue", "bar", [new("a", "Revenue", [new("a", " =HYPERLINK(\"unsafe\")", 100), new("b", "Missing", null)])], Currency: "SEK");
        var grouped = bar with { Key = "grouped", Title = "Grouped bars", Series = [new("one", "This year", [new("a", "Jan", 100), new("b", "Feb", 150)]), new("two", "Last year", [new("b", "Feb", 80), new("a", "Jan", 90)])] };
        return [bar, grouped, grouped with { Key = "stacked", Title = "Stacked bars", Stacking = "normal", Orientation = "horizontal" }, grouped with { Key = "percent", Title = "Percent bars", Stacking = "percent" },
            new("pie", "Revenue mix", "pie", [new("s", "Mix", [new("a", "Products", 70), new("b", "Services", 30)])]),
            new("scatter", "Revenue and margin", "scatter", [new("s", "Customers", [new("a", "Acme", 20, 100), new("b", "Beta", null, 50)])], XAxisLabel: "Revenue", YAxisLabel: "Margin"),
            new("waterfall", "Crossing zero", "waterfall", [new("s", "Cash movement", [new("open", "Opening", -100, IsTotal: true), new("in", "Receipts", 150), new("out", "Payments", -80), new("close", "Closing", -30, IsTotal: true)])], Currency: "SEK")];
    }

    internal static ReportRunDetail Run(ChartDefinition[]? definitions = null)
    {
        var run = ReportRendererTests.Run();
        var sections = run.Result!.Sections.ToList();
        var charts = (definitions ?? Charts()).Select(chart => chart with { Series = chart.Series.Select(series => series with { Points = series.Points.Select(point =>
        {
            var key = chart.Key + "." + series.Key + "." + point.Key;
            sections.Add(new(key, point.Label, [new("value", "Value", "number"), new("x", "X", "number")],
                [new("point", new Dictionary<string, ReportCell> { ["value"] = new(Number: point.Value, Currency: chart.Currency), ["x"] = new(Number: point.X) })]));
            return point with { ValueSource = new(key, "point", "value"), XSource = point.X.HasValue ? new(key, "point", "x") : null };
        }).ToArray() }).ToArray() }).ToArray();
        return run with { Result = run.Result with { Sections = sections, Charts = charts } };
    }
}
