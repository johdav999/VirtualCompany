using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;
using Microsoft.Extensions.Configuration;
using UglyToad.PdfPig;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Infrastructure.Operations.Reporting;
using VirtualCompany.Shared.Reporting;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed class ReportRendererTests
{
    [Fact]
    public void Swedish_downloads_translate_export_labels_and_preserve_evidence()
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("sv-SE");
            var run = Run();
            var csv = Encoding.UTF8.GetString(new ReportCsvRenderer().Render(run).Content);
            Assert.Contains("\"Rapportnyckel\"", csv);
            Assert.Contains("\"Källänk\"", csv);
            Assert.Contains("1234.56 SEK", csv);
            Assert.Contains("source-42", csv);

            using var stream = new MemoryStream(new ReportXlsxRenderer().Render(run).Content);
            using var book = SpreadsheetDocument.Open(stream, false);
            var names = book.WorkbookPart!.Workbook.Descendants<Sheet>().Select(sheet => sheet.Name!.Value);
            Assert.Contains("Rapportdetaljer", names);
            Assert.Contains("Källor", names);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void Csv_retains_scope_unicode_and_protects_formula_text()
    {
        var download = new ReportCsvRenderer().Render(Run());
        var csv = Encoding.UTF8.GetString(download.Content);
        Assert.Contains("Årsrapport", csv);
        Assert.Contains("' =HYPERLINK", csv);
        Assert.Contains("1234.56 SEK", csv);
        Assert.Contains("retained-evidence-checksum", csv);
        Assert.Contains("fiscalPeriodId", csv);
        Assert.Contains("source-42", csv);
    }

    [Fact]
    public void Excel_has_valid_schema_numeric_amounts_explicit_currencies_and_literal_formula_text()
    {
        var download = new ReportXlsxRenderer().Render(Run());
        using var stream = new MemoryStream(download.Content);
        using var book = SpreadsheetDocument.Open(stream, false);
        Assert.Empty(new OpenXmlValidator().Validate(book));
        var cells = book.WorkbookPart!.WorksheetParts.SelectMany(part => part.Worksheet.Descendants<Cell>()).ToArray();
        Assert.Contains(cells, cell => cell.DataType?.Value == CellValues.Number && cell.CellValue?.Text == "1234.56");
        Assert.Contains(cells, cell => cell.DataType?.Value == CellValues.InlineString && cell.InnerText == "SEK");
        Assert.Contains(cells, cell => cell.DataType?.Value == CellValues.InlineString && cell.InnerText == " =HYPERLINK(\"unsafe\")");
        Assert.DoesNotContain(cells, cell => cell.CellFormula is not null);
    }

    [Fact]
    public void Json_preserves_native_evidence_and_ignores_artifact_cache_changes()
    {
        var run = Run();
        var renderer = new ReportJsonRenderer();
        var first = renderer.Render(run);
        var second = renderer.Render(run with { Artifacts = [new(Guid.NewGuid(), "csv", "report.csv", "text/csv", "filehash", DateTime.UtcNow)] });
        Assert.Equal(first.Checksum, second.Checksum);
        using var json = JsonDocument.Parse(first.Content);
        Assert.Equal("original-source-version", json.RootElement.GetProperty("result").GetProperty("nativePayload").GetProperty("version").GetString());
    }

    [Fact]
    public void Pdf_wraps_long_rows_across_pages_and_preserves_unicode_and_amounts()
    {
        var run = Run();
        var section = run.Result!.Sections[0];
        var manyRows = Enumerable.Range(0, 70).Select(index => section.Rows[0] with { Key = index.ToString() }).ToArray();
        run = run with { Result = run.Result with { Sections = [section with { Rows = manyRows }] } };
        var renderer = new ReportPdfRenderer(new ConfigurationBuilder().Build());
        var download = renderer.Render(run);
        using var pdf = PdfDocument.Open(download.Content);
        Assert.True(pdf.NumberOfPages > 1);
        var text = string.Join(" ", pdf.GetPages().Select(page => page.Text));
        Assert.Contains("Årsrapport", text);
        Assert.Contains("1234.56 SEK", text);
        Assert.Contains("source-42", text);
        Assert.All(pdf.GetPages(), page => Assert.All(page.Letters, letter =>
        {
            Assert.True(letter.BoundingBox.Left >= 0);
            Assert.True(letter.BoundingBox.Right <= page.Width);
            Assert.True(letter.BoundingBox.Bottom >= 0);
            Assert.True(letter.BoundingBox.Top <= page.Height);
        }));
    }

    [Fact]
    public void Incomplete_reports_cannot_be_exported_as_completed_documents()
    {
        var run = Run() with { Summary = Run().Summary with { Status = "queued" } };
        Assert.Throws<ReportingException>(() => new ReportCsvRenderer().Render(run));
        var blocked = Run();
        blocked = blocked with { Result = blocked.Result! with { Blockers = [new("missing", "Required source missing")] } };
        Assert.Throws<ReportingException>(() => new ReportXlsxRenderer().Render(blocked));
    }

    [Fact]
    public void Pack_exports_keep_each_child_scope_and_calculation_version()
    {
        var run = Run();
        var first = run.Result!;
        var second = first with { ReportKey = "finance.budget_variance", Title = "Budget variance",
            CalculationVersion = "planning-version-3",
            Parameters = new(new Dictionary<string, string> { ["budgetVersion"] = "approved-budget-v7" }) };
        run = run with { Result = first with { ReportKey = "reporting.pack", Title = "Monthly report",
            NativePayload = JsonSerializer.SerializeToElement(new[] { first, second }) } };
        var csv = Encoding.UTF8.GetString(new ReportCsvRenderer().Render(run).Content);
        Assert.Contains("Budget variance - budgetVersion", csv);
        Assert.Contains("approved-budget-v7", csv);
        Assert.Contains("planning-version-3", csv);
    }

    internal static ReportRunDetail Run()
    {
        var now = new DateTime(2026, 11, 12, 9, 0, 0, DateTimeKind.Utc);
        var parameters = new ReportParameters(new Dictionary<string, string> { ["fiscalPeriodId"] = Guid.NewGuid().ToString() });
        var result = new ReportResult("finance.profit_loss", "Årsrapport", now, "Retained posted journals", "v1", parameters,
            [new("income", "Income statement", [new("label", "Account"), new("amount", "Amount", "number")],
                [new("sales", new Dictionary<string, ReportCell>
                {
                    ["label"] = new(Text: " =HYPERLINK(\"unsafe\")"),
                    ["amount"] = new(Number: 1234.56m, Currency: "SEK")
                }, [new("journal", "source-42", "Journal evidence")])])],
            [new("coverage", "Based on posted journals through period end.")], [], [],
            JsonSerializer.SerializeToElement(new { version = "original-source-version" }));
        return new(new(Guid.NewGuid(), Guid.NewGuid(), result.ReportKey, result.Title, "completed", "manual", now, now,
            null, null, "retained-evidence-checksum"), parameters, result, []);
    }
}
