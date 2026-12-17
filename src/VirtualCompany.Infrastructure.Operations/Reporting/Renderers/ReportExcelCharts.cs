using System.Globalization;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Drawing.Charts;
using DocumentFormat.OpenXml.Drawing.Spreadsheet;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using VirtualCompany.Shared.Charts;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

/// <summary>Editable OOXML charts with numeric worksheet sources and cached values for non-calculating readers.</summary>
internal static class ReportExcelCharts
{
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace D = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly string[] Colors = ["2563EB", "0D9488", "7C3AED", "D97706", "0284C7", "BE185D", "475569", "16A34A"];

    public static void Add(WorkbookPart workbook, IReadOnlyList<ChartDefinition> charts)
    {
        if (charts.Count == 0) return;
        var provenance = new List<S.Row> { new(new[] { ReportExportLabels.Get("Chart"), ReportExportLabels.Get("Series"), ReportExportLabels.Get("Point"), ReportExportLabels.Get("Coordinate"), ReportExportLabels.Get("Section"), ReportExportLabels.Get("Row"), ReportExportLabels.Get("Column"), ReportExportLabels.Get("Multiplier"), ReportExportLabels.Get("Unit"), ReportExportLabels.Get("ChildCurrency") }.Select(ReportXlsxRenderer.TextCell)) };
        foreach (var chart in charts)
            foreach (var series in chart.Series)
                foreach (var point in series.Points)
                    foreach (var source in new[] { (Coordinate: "Value", Reference: point.ValueSource), (Coordinate: "X", Reference: point.XSource) }.Where(x => x.Reference is not null))
                        provenance.Add(new S.Row(new[] { chart.Key, series.Key, point.Key, source.Coordinate, source.Reference!.SectionKey, source.Reference.RowKey, source.Reference.ColumnKey,
                            source.Reference.Multiplier.ToString(CultureInfo.InvariantCulture), chart.Unit ?? "", chart.Currency ?? "" }.Select(ReportXlsxRenderer.TextCell)));
        ReportXlsxRenderer.AddSheet(workbook, ReportExportLabels.Get("ChartSources"), provenance);
        var sheet = ReportXlsxRenderer.AddSheet(workbook, ReportExportLabels.Get("Charts"), [new S.Row(ReportXlsxRenderer.TextCell(ReportExportLabels.Get("ReportChartsEditableSourceValuesAreIn")))]);
        var drawings = sheet.AddNewPart<DrawingsPart>();
        var drawing = new XElement(D + "wsDr", new XAttribute(XNamespace.Xmlns + "c", C), new XAttribute(XNamespace.Xmlns + "a", A), new XAttribute(XNamespace.Xmlns + "r", R));
        for (var i = 0; i < charts.Count; i++)
        {
            var chart = charts[i];
            var dataName = ReportExportLabels.Format("ChartData0", i + 1);
            var data = BuildData(chart);
            var rows = new List<S.Row> { new(data.Headers.Select(ReportXlsxRenderer.TextCell)) };
            rows.AddRange(data.Rows.Select(values => new S.Row(values)));
            var dataSheet = ReportXlsxRenderer.AddSheet(workbook, dataName, rows);
            SetCellReferences(dataSheet);
            var part = drawings.AddNewPart<ChartPart>();
            part.ChartSpace = new ChartSpace(ChartXml(chart, dataName, data).ToString(SaveOptions.DisableFormatting));
            part.ChartSpace.Save();
            drawing.Add(Anchor(drawings.GetIdOfPart(part), i, chart.Title));
        }
        drawings.WorksheetDrawing = new WorksheetDrawing(drawing.ToString(SaveOptions.DisableFormatting));
        drawings.WorksheetDrawing.Save();
        sheet.Worksheet.Append(new S.Drawing { Id = sheet.GetIdOfPart(drawings) });
        sheet.Worksheet.Save();
        workbook.Workbook.CalculationProperties = new CalculationProperties { FullCalculationOnLoad = true, ForceFullCalculation = true };
    }

    private sealed record Data(string[] Headers, List<S.Cell[]> Rows, string[] Labels, List<DataSeries> Series);
    private sealed record DataSeries(string Name, int ValueColumn, decimal?[] Values, int? XColumn = null, decimal?[]? XValues = null, string? Color = null, bool Hidden = false);

    private static Data BuildData(ChartDefinition chart)
    {
        if (chart.Kind == ChartKinds.Waterfall) return WaterfallData(chart);
        if (chart.Kind == ChartKinds.Scatter)
        {
            var rows = new List<S.Cell[]>();
            var max = chart.Series.Max(s => s.Points.Count);
            for (var row = 0; row < max; row++)
            {
                var cells = new List<S.Cell>();
                foreach (var series in chart.Series)
                {
                    var point = series.Points.ElementAtOrDefault(row);
                    cells.Add(ReportXlsxRenderer.TextCell(point?.Label ?? ""));
                    cells.Add(Number(point?.X));
                    cells.Add(Number(point?.Value));
                }
                rows.Add(cells.ToArray());
            }
            return new(chart.Series.SelectMany(s => new[] { s.Name + ReportExportLabels.Get("Label"), s.Name + " X", s.Name + " Y" }).ToArray(), rows, [],
                chart.Series.Select((s, i) => new DataSeries(s.Name, i * 3 + 3, s.Points.Select(p => p.Value).ToArray(), i * 3 + 2, s.Points.Select(p => p.X).ToArray())).ToList());
        }
        var categories = chart.Series.SelectMany(s => s.Points).DistinctBy(p => p.Key).ToArray();
        var values = chart.Series.Select(s => categories.Select(p => s.Points.FirstOrDefault(x => x.Key == p.Key)?.Value).ToArray()).ToArray();
        if (chart.Stacking == ChartStacking.Percent)
        {
            var complete = categories.Select((_, row) => values.All(series => series[row].HasValue)).ToArray();
            var rows = categories.Select((point, row) => new[] { ReportXlsxRenderer.TextCell(point.Label) }
                .Concat(values.Select(series => Number(series[row])))
                .Concat(values.Select((series, index) => complete[row]
                    ? Formula($"IF(COUNT($B{row + 2}:${Column(values.Length + 1)}{row + 2})={values.Length},{Column(index + 2)}{row + 2},NA())", series[row]!.Value)
                    : new S.Cell { DataType = CellValues.Error, CellFormula = new CellFormula($"IF(COUNT($B{row + 2}:${Column(values.Length + 1)}{row + 2})={values.Length},{Column(index + 2)}{row + 2},NA())"), CellValue = new S.CellValue("#N/A") })).ToArray()).ToList();
            return new([ReportExportLabels.Get("Category"), .. chart.Series.Select(s => s.Name + ReportExportLabels.Get("Retained")), .. chart.Series.Select(s => s.Name + ReportExportLabels.Get("SuffixChart"))], rows,
                categories.Select(p => p.Label).ToArray(), chart.Series.Select((series, index) => new DataSeries(series.Name, values.Length + index + 2, values[index].Select((value, row) => complete[row] ? value : null).ToArray())).ToList());
        }
        return new([ReportExportLabels.Get("Category"), .. chart.Series.Select(s => s.Name)], categories.Select((p, row) =>
            new[] { ReportXlsxRenderer.TextCell(p.Label) }.Concat(values.Select(series => Number(series[row]))).ToArray()).ToList(),
            categories.Select(p => p.Label).ToArray(), chart.Series.Select((s, i) => new DataSeries(s.Name, i + 2, values[i])).ToList());
    }

    private static Data WaterfallData(ChartDefinition chart)
    {
        string[] headers = [ReportExportLabels.Get("Category"), ReportExportLabels.Get("RetainedValueDelta"), ReportExportLabels.Get("Total1Yes"), ReportExportLabels.Get("Start"), ReportExportLabels.Get("End"), ReportExportLabels.Get("PositiveBase"), ReportExportLabels.Get("NegativeBase"), ReportExportLabels.Get("IncreaseAboveZero"), ReportExportLabels.Get("DecreaseAboveZero"), ReportExportLabels.Get("IncreaseBelowZero"), ReportExportLabels.Get("DecreaseBelowZero"), ReportExportLabels.Get("TotalAboveZero"), ReportExportLabels.Get("TotalBelowZero")];
        var points = chart.Series.Single().Points;
        var rows = new List<S.Cell[]>();
        var cached = Enumerable.Range(0, 8).Select(_ => new List<decimal?>()).ToArray();
        decimal running = 0;
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            var r = i + 2;
            var start = point.IsTotal ? 0 : running;
            var end = point.IsTotal ? point.Value!.Value : start + point.Value!.Value;
            running = end;
            var posBase = Math.Min(Math.Max(start, 0), Math.Max(end, 0));
            var negBase = Math.Max(Math.Min(start, 0), Math.Min(end, 0));
            var pos = Math.Abs(Math.Max(end, 0) - Math.Max(start, 0));
            var neg = -Math.Abs(Math.Min(end, 0) - Math.Min(start, 0));
            decimal[] values = [posBase, negBase, !point.IsTotal && end >= start ? pos : 0, !point.IsTotal && end < start ? pos : 0,
                !point.IsTotal && end >= start ? neg : 0, !point.IsTotal && end < start ? neg : 0, point.IsTotal ? pos : 0, point.IsTotal ? neg : 0];
            string[] formulas = [$"MIN(MAX(D{r},0),MAX(E{r},0))", $"MAX(MIN(D{r},0),MIN(E{r},0))",
                $"IF(AND(C{r}=0,E{r}>=D{r}),ABS(MAX(E{r},0)-MAX(D{r},0)),0)", $"IF(AND(C{r}=0,E{r}<D{r}),ABS(MAX(E{r},0)-MAX(D{r},0)),0)",
                $"IF(AND(C{r}=0,E{r}>=D{r}),-ABS(MIN(E{r},0)-MIN(D{r},0)),0)", $"IF(AND(C{r}=0,E{r}<D{r}),-ABS(MIN(E{r},0)-MIN(D{r},0)),0)",
                $"IF(C{r}=1,MAX(E{r},0),0)", $"IF(C{r}=1,MIN(E{r},0),0)"];
            var cells = new List<S.Cell> { ReportXlsxRenderer.TextCell(point.Label), Number(point.Value), Number(point.IsTotal ? 1 : 0),
                Formula($"IF(C{r}=1,0,{(i == 0 ? "0" : $"E{r - 1}")})", start), Formula($"IF(C{r}=1,B{r},D{r}+B{r})", end) };
            for (var j = 0; j < values.Length; j++) { cells.Add(Formula(formulas[j], values[j])); cached[j].Add(values[j]); }
            rows.Add(cells.ToArray());
        }
        string[] colors = ["FFFFFF", "FFFFFF", "2563EB", "DC2626", "2563EB", "DC2626", "1E3A8A", "1E3A8A"];
        return new(headers, rows, points.Select(p => p.Label).ToArray(), cached.Select((values, i) => new DataSeries(headers[i + 5], i + 6, values.ToArray(), Color: colors[i], Hidden: i < 2)).ToList());
    }

    private static XElement ChartXml(ChartDefinition chart, string sheetName, Data data)
    {
        var plot = new XElement(C + "plotArea", new XElement(C + "layout"));
        var scatter = chart.Kind == ChartKinds.Scatter;
        var pie = chart.Kind == ChartKinds.Pie;
        var horizontal = chart.Orientation == "horizontal";
        XElement type;
        if (scatter) type = new XElement(C + "scatterChart", Val("scatterStyle", "marker"), Val("varyColors", 0));
        else if (pie) type = new XElement(C + "pieChart", Val("varyColors", 1));
        else type = new XElement(C + "barChart", Val("barDir", horizontal ? "bar" : "col"), Val("grouping", chart.Kind == ChartKinds.Waterfall || chart.Stacking == ChartStacking.Normal ? "stacked" : chart.Stacking == ChartStacking.Percent ? "percentStacked" : "clustered"), Val("varyColors", 0));
        for (var i = 0; i < data.Series.Count; i++)
        {
            var series = data.Series[i];
            var ser = new XElement(C + "ser", Val("idx", i), Val("order", i), new XElement(C + "tx", new XElement(C + "v", series.Name)),
                new XElement(C + "spPr", series.Hidden ? new XElement(A + "noFill") : new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", series.Color ?? Colors[i % Colors.Length]))), new XElement(A + "ln", new XElement(A + "noFill"))));
            if (scatter)
            {
                ser.Add(new XElement(C + "marker", Val("symbol", "circle"), Val("size", 6)),
                    new XElement(C + "xVal", NumericReference(sheetName, series.XColumn!.Value, series.XValues!)),
                    new XElement(C + "yVal", NumericReference(sheetName, series.ValueColumn, series.Values)));
            }
            else
            {
                if (pie) for (var pointIndex = 0; pointIndex < data.Labels.Length; pointIndex++)
                    ser.Add(new XElement(C + "dPt", Val("idx", pointIndex), new XElement(C + "spPr", new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", Colors[pointIndex % Colors.Length]))))));
                ser.Add(new XElement(C + "cat", StringReference(sheetName, data.Labels)), new XElement(C + "val", NumericReference(sheetName, series.ValueColumn, series.Values)));
            }
            type.Add(ser);
        }
        if (!pie)
        {
            if (!scatter) type.Add(Val("gapWidth", 70), Val("overlap", chart.Kind == ChartKinds.Waterfall || chart.Stacking != ChartStacking.None ? 100 : 0));
            type.Add(Val("axId", 1), Val("axId", 2));
        }
        plot.Add(type);
        if (!pie)
        {
            plot.Add(Axis(scatter, 1, 2, horizontal && !scatter ? "l" : "b", chart.XAxisLabel, false));
            plot.Add(Axis(true, 2, 1, horizontal && !scatter ? "b" : "l", chart.YAxisLabel ?? chart.Currency ?? chart.Unit, chart.Stacking == ChartStacking.Percent));
        }
        var body = new XElement(C + "chart", Title(chart.Title), Val("autoTitleDeleted", 0), plot);
        if (chart.Kind != ChartKinds.Waterfall) body.Add(new XElement(C + "legend", Val("legendPos", "b"), new XElement(C + "layout"), Val("overlay", 0)));
        body.Add(Val("plotVisOnly", 1), Val("dispBlanksAs", "gap"), Val("showDLblsOverMax", 0));
        return new XElement(C + "chartSpace", new XAttribute(XNamespace.Xmlns + "a", A), Val("date1904", 0), Val("lang", "en-US"), body);
    }

    private static XElement Axis(bool numeric, int id, int crossId, string position, string? title, bool percent)
    {
        var axis = new XElement(C + (numeric ? "valAx" : "catAx"), Val("axId", id), new XElement(C + "scaling", Val("orientation", "minMax")), Val("delete", 0), Val("axPos", position));
        if (!string.IsNullOrWhiteSpace(title)) axis.Add(Title(title));
        if (numeric) axis.Add(new XElement(C + "numFmt", new XAttribute("formatCode", percent ? "0%" : "#,##0.##"), new XAttribute("sourceLinked", 0)));
        axis.Add(Val("majorTickMark", "none"), Val("minorTickMark", "none"), Val("tickLblPos", "nextTo"), Val("crossAx", crossId), Val("crosses", "autoZero"));
        if (numeric) axis.Add(Val("crossBetween", "between"));
        else axis.Add(Val("auto", 1), Val("lblAlgn", "ctr"), Val("lblOffset", 100));
        return axis;
    }

    private static XElement Title(string text) => new(C + "title", new XElement(C + "tx", new XElement(C + "rich", new XElement(A + "bodyPr"), new XElement(A + "lstStyle"), new XElement(A + "p", new XElement(A + "r", new XElement(A + "rPr", new XAttribute("lang", "en-US")), new XElement(A + "t", text))))), new XElement(C + "layout"), Val("overlay", 0));
    private static XElement Val(string name, object value) => new(C + name, new XAttribute("val", value));
    private static XElement NumericReference(string sheet, int column, decimal?[] values) => new(C + "numRef", new XElement(C + "f", Range(sheet, column, values.Length)),
        new XElement(C + "numCache", new XElement(C + "formatCode", "General"), Val("ptCount", values.Length), values.Select((value, index) => value is null ? null : new XElement(C + "pt", new XAttribute("idx", index), new XElement(C + "v", value.Value.ToString("G29", CultureInfo.InvariantCulture))))));
    private static XElement StringReference(string sheet, string[] values) => new(C + "strRef", new XElement(C + "f", Range(sheet, 1, values.Length)), new XElement(C + "strCache", Val("ptCount", values.Length), values.Select((value, index) => new XElement(C + "pt", new XAttribute("idx", index), new XElement(C + "v", value)))));
    private static string Range(string sheet, int column, int count) => $"'{sheet.Replace("'", "''")}'!${Column(column)}$2:${Column(column)}${count + 1}";
    private static string Column(int number) { var name = ""; while (number > 0) { number--; name = (char)('A' + number % 26) + name; number /= 26; } return name; }
    private static S.Cell Number(decimal? value) => value.HasValue ? new S.Cell { DataType = CellValues.Number, CellValue = new S.CellValue(value.Value.ToString("G29", CultureInfo.InvariantCulture)) } : new S.Cell();
    private static S.Cell Formula(string formula, decimal value) => new() { DataType = CellValues.Number, CellFormula = new CellFormula(formula), CellValue = new S.CellValue(value.ToString("G29", CultureInfo.InvariantCulture)) };
    private static void SetCellReferences(WorksheetPart part)
    {
        uint rowIndex = 0;
        foreach (var row in part.Worksheet.Descendants<S.Row>())
        {
            row.RowIndex = ++rowIndex;
            var column = 0;
            foreach (var cell in row.Elements<S.Cell>()) cell.CellReference = Column(++column) + rowIndex;
        }
        part.Worksheet.Save();
    }

    private static XElement Anchor(string relation, int index, string title) => new(D + "twoCellAnchor", new XAttribute("editAs", "oneCell"),
        Marker("from", 0, 2 + index * 24), Marker("to", 10, 24 + index * 24),
        new XElement(D + "graphicFrame", new XAttribute("macro", ""), new XElement(D + "nvGraphicFramePr", new XElement(D + "cNvPr", new XAttribute("id", index + 1), new XAttribute("name", ReportExportLabels.Get("ReportChart") + (index + 1)), new XAttribute("descr", title)), new XElement(D + "cNvGraphicFramePr")),
            new XElement(D + "xfrm", new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(A + "ext", new XAttribute("cx", 0), new XAttribute("cy", 0))),
            new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", C.NamespaceName), new XElement(C + "chart", new XAttribute(R + "id", relation))))), new XElement(D + "clientData"));
    private static XElement Marker(string name, int column, int row) => new(D + name, new XElement(D + "col", column), new XElement(D + "colOff", 0), new XElement(D + "row", row), new XElement(D + "rowOff", 0));
}
