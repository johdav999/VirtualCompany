using Microsoft.Extensions.Configuration;
using System.Text;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

public sealed class ReportPdfRenderer(IConfiguration configuration, IChartImageRenderer? chartRenderer = null) : IReportRenderer
{
    public string Format => "pdf";

    public ReportDownload Render(ReportRunDetail run) => RenderAsync(run, CancellationToken.None).GetAwaiter().GetResult();

    public async Task<ReportDownload> RenderAsync(ReportRunDetail run, CancellationToken cancellationToken)
    {
        var result = ReportExportContent.Result(run);
        var configured = configuration["Reporting:PdfFontPath"];
        var fontPath = new[] { configured, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf"),
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/truetype/liberation2/LiberationSans-Regular.ttf" }
            .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path));
        if (fontPath is null)
            throw new ReportingException("report_pdf_font_unavailable", ReportExportLabels.Get("ConfigureReportingPdffontpathWithAReadableTruetype"));
        var document = new PdfDocumentBuilder();
        var font = document.AddTrueTypeFont(File.ReadAllBytes(fontPath));
        PdfPageBuilder page = null!;
        double y = 0;
        var pageNumber = 0;
        void NewPage()
        {
            page = document.AddPage(PageSize.A4);
            pageNumber++;
            y = 790;
            page.AddText(ReportExportLabels.Format("Report0Page1", run.Summary.Id.ToString("N"), pageNumber), 8, new PdfPoint(40, 25), font);
        }
        NewPage();

        void Write(string text, double size = 10)
        {
            // Measure each line using the embedded font so names and amounts wrap without clipping.
            foreach (var paragraph in text.Replace("\r", "").Split('\n'))
            {
                var line = "";
                foreach (var rune in paragraph.EnumerateRunes())
                {
                    var candidate = line + rune;
                    var letters = page.MeasureText(candidate, size, new PdfPoint(0, 0), font);
                    if (line.Length > 0 && letters.Count > 0 && letters.Max(x => x.BoundingBox.Right) > 510)
                    {
                        if (y < 55) NewPage();
                        page.AddText(line, size, new PdfPoint(40, y), font);
                        y -= size + 5;
                        line = rune.ToString();
                    }
                    else line = candidate;
                }
                if (y < 55) NewPage();
                if (line.Length > 0) page.AddText(line, size, new PdfPoint(40, y), font);
                y -= size + 5;
            }
        }

        Write(result.Title, 18);
        foreach (var metadata in ReportExportContent.Metadata(run).Skip(1)) Write(string.Join("  ", metadata), 9);
        foreach (var chart in result.Charts ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (chartRenderer is null)
                throw new ReportingException("report_chart_runtime_unavailable", ReportExportLabels.Get("TheReportChartRendererMustBeRegistered"));
            var image = await chartRenderer.RenderAsync(chart, 1200, 720, cancellationToken);
            NewPage();
            Write(chart.Title, 16);
            if (!string.IsNullOrWhiteSpace(chart.Description)) Write(chart.Description, 9);
            Write(string.Join(" · ", new[] { chart.Unit, chart.Currency }.Where(value => !string.IsNullOrWhiteSpace(value))), 9);
            const double imageHeight = 306;
            if (y - imageHeight < 55) NewPage();
            page.AddPng(image.Png, new PdfRectangle(40, y - imageHeight, 550, y));
            y -= imageHeight + 18;
            Write(ReportExportLabels.Format("Renderer0ChartDefinition1", image.RendererVersion, chart.Version), 8);
            Write(ReportExportLabels.Get("ChartData"), 11);
            // Text remains selectable and gives every chart an accessible numerical alternative.
            foreach (var series in chart.Series)
                foreach (var point in series.Points)
                    Write($"{series.Name} · {point.Label}: {(point.Value?.ToString("G29", System.Globalization.CultureInfo.InvariantCulture) ?? ReportExportLabels.Get("Unavailable"))}" +
                        (chart.Kind == "scatter" ? $"  (X: {point.X?.ToString("G29", System.Globalization.CultureInfo.InvariantCulture) ?? ReportExportLabels.Get("Unavailable")})" : ""), 9);
        }
        foreach (var section in result.Sections)
        {
            Write("", 6);
            Write(section.Title, 14);
            foreach (var row in section.Rows)
            {
                foreach (var column in section.Columns)
                    Write(column.Label + "  " + ReportExportContent.Text(row.Cells.GetValueOrDefault(column.Key)));
                Write("", 4);
            }
        }
        Write(ReportExportLabels.Get("SourceEvidence"), 14);
        foreach (var source in result.Sources.Concat(result.Sections.SelectMany(s => s.Rows).SelectMany(r => r.Sources ?? [])).Distinct())
            Write($"{source.Label}  {source.Kind}  {source.Reference}  {source.Url}", 8);
        return ReportExportContent.Download(run, Format, "application/pdf", document.Build());
    }
}
