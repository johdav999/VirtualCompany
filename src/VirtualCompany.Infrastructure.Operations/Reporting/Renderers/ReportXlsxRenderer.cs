using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

public sealed class ReportXlsxRenderer : IReportRenderer
{
    public string Format => "xlsx";

    public ReportDownload Render(ReportRunDetail run)
    {
        var report = ReportExportContent.Result(run);
        using var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook(new Sheets());
            AddSheet(workbook, ReportExportLabels.Get("ReportDetails"), ReportExportContent.Metadata(run).Select(values => new Row(values.Select(TextCell))));
            var index = 1;
            foreach (var section in report.Sections)
            {
                var columns = section.Columns.Select(column => (Column: column,
                    HasCurrency: section.Rows.Any(row => !string.IsNullOrEmpty(row.Cells.GetValueOrDefault(column.Key)?.Currency)))).ToArray();
                var rows = new List<Row> { new(TextCell(section.Title)) };
                var header = new Row();
                foreach (var column in columns)
                {
                    header.Append(TextCell(column.Column.Label));
                    if (column.HasCurrency) header.Append(TextCell(column.Column.Label + ReportExportLabels.Get("Currency")));
                }
                rows.Add(header);
                foreach (var source in section.Rows)
                {
                    var row = new Row();
                    foreach (var column in columns)
                    {
                        var value = source.Cells.GetValueOrDefault(column.Column.Key);
                        row.Append(value?.Number is decimal number
                            ? new Cell { DataType = CellValues.Number, CellValue = new CellValue(number.ToString("G29", CultureInfo.InvariantCulture)) }
                            : TextCell(value?.Text ?? ""));
                        if (column.HasCurrency) row.Append(TextCell(value?.Currency ?? ""));
                    }
                    rows.Add(row);
                }
                AddSheet(workbook, ReportExportLabels.Format("Report0", index++), rows);
            }
            var evidence = report.Sources.Concat(report.Sections.SelectMany(s => s.Rows).SelectMany(r => r.Sources ?? [])).Distinct();
            AddSheet(workbook, ReportExportLabels.Get("Sources"), new[] { new Row(new[] { ReportExportLabels.Get("Kind"), ReportExportLabels.Get("Reference"), ReportExportLabels.Get("Description"), ReportExportLabels.Get("SourceLink") }.Select(TextCell)) }
                .Concat(evidence.Select(source => new Row(new[] { source.Kind, source.Reference, source.Label, source.Url ?? "" }.Select(TextCell)))));
            ReportExcelCharts.Add(workbook, report.Charts ?? []);
            workbook.Workbook.Save();
        }
        return ReportExportContent.Download(run, Format, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", stream.ToArray());
    }

    internal static Cell TextCell(string value) => new()
    {
        DataType = CellValues.InlineString,
        InlineString = new InlineString(new Text(value) { Space = SpaceProcessingModeValues.Preserve })
    };

    internal static WorksheetPart AddSheet(WorkbookPart workbook, string name, IEnumerable<Row> rows)
    {
        var sheet = workbook.AddNewPart<WorksheetPart>();
        sheet.Worksheet = new Worksheet(new SheetViews(new SheetView(new Pane
        {
            VerticalSplit = 2, TopLeftCell = "A3", ActivePane = PaneValues.BottomLeft, State = PaneStateValues.Frozen
        }) { WorkbookViewId = 0 }), new Columns(new Column { Min = 1, Max = 100, Width = 25, CustomWidth = true }), new SheetData(rows));
        var sheets = workbook.Workbook!.GetFirstChild<Sheets>()!;
        sheets.Append(new Sheet { Id = workbook.GetIdOfPart(sheet), SheetId = (uint)sheets.ChildElements.Count + 1, Name = name });
        sheet.Worksheet.Save();
        return sheet;
    }
}
