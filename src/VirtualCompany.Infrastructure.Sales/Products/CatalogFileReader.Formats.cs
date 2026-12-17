using System.Globalization;
using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.VisualBasic.FileIO;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Infrastructure.Products;

internal static partial class CatalogFileReader
{
    private const int ExpandedWorkbookBytes = 32 * 1024 * 1024;
    private sealed record CellData(string Text, bool Numeric = false, bool Formula = false);
    private sealed record RawRow(int Number, IReadOnlyList<CellData?> Cells)
    {
        internal CellData? At(int index) => index >= 0 && index < Cells.Count ? Cells[index] : null;
        internal string? TextAt(int index) => Clean(At(index)?.Text);
    }

    private sealed record Table(IReadOnlyList<string> Sheets, string? Sheet, IReadOnlyList<RawRow> Rows,
        string? Error = null);

    private sealed class FormatError(string code) : Exception
    {
        internal string Code { get; } = code;
    }

    private static MemoryStream Buffer(Stream input, CancellationToken ct)
    {
        if (input.CanSeek && input.Length - input.Position > CatalogFileImportLimits.FileBytes)
            throw new FormatError("file_too_large");
        var buffer = new MemoryStream();
        try
        {
            var bytes = new byte[8192];
            int count;
            while ((count = input.Read(bytes, 0, bytes.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                if (buffer.Length + count > CatalogFileImportLimits.FileBytes)
                    throw new FormatError("file_too_large");
                buffer.Write(bytes, 0, count);
            }
            buffer.Position = 0;
            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    private static TextFieldParser CsvParser(string data, string delimiter)
    {
        var parser = new TextFieldParser(new StringReader(data))
        {
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false
        };
        parser.SetDelimiters(delimiter);
        return parser;
    }

    private static int HeaderWidth(string data, string delimiter)
    {
        using var parser = CsvParser(data, delimiter);
        try { return parser.ReadFields()?.Length ?? 0; }
        catch (MalformedLineException) { return 0; }
    }

    private static Table ReadCsv(Stream stream, CancellationToken ct)
    {
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
        var data = reader.ReadToEnd();
        if (data.Contains('\0')) throw new FormatError("invalid_file");
        var delimiter = new[] { ",", ";", "\t" }.MaxBy(candidate => HeaderWidth(data, candidate))!;
        using var parser = CsvParser(data, delimiter);
        var rows = new List<RawRow>();
        while (!parser.EndOfData)
        {
            ct.ThrowIfCancellationRequested();
            var number = (int)parser.LineNumber;
            var fields = parser.ReadFields();
            if (fields is not null)
                AddRow(rows, number, Array.ConvertAll(fields, value => new CellData(value)));
        }
        return new([], null, rows);
    }

    private static Table ReadWorkbook(MemoryStream stream, string? selectedSheet, CancellationToken ct)
    {
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        {
            if (zip.Entries.Count > 1024 || zip.Entries.Sum(entry => (decimal)entry.Length) > ExpandedWorkbookBytes)
                throw new FormatError("file_too_large");
        }
        stream.Position = 0;
        using var document = SpreadsheetDocument.Open(stream, false, new OpenSettings
        {
            MaxCharactersInPart = ExpandedWorkbookBytes
        });
        if (document.DocumentType != SpreadsheetDocumentType.Workbook)
            throw new FormatError("invalid_file");
        var workbook = document.WorkbookPart ?? throw new FormatError("invalid_file");
        var sheets = workbook.Workbook?.Sheets?.Elements<Sheet>()
            .Where(s => s.Id?.Value is { } id && workbook.TryGetPartById(id, out var part) && part is WorksheetPart)
            .ToArray() ?? [];
        var names = sheets.Select(sheet => sheet.Name?.Value ?? "").ToArray();
        var selected = selectedSheet is null ? sheets.FirstOrDefault() :
            sheets.SingleOrDefault(sheet => string.Equals(sheet.Name?.Value, selectedSheet, StringComparison.Ordinal));
        if (selected?.Id?.Value is not { } sheetId)
            return new(names, null, [], sheets.Length == 0 ? "empty_file" : "invalid_sheet");

        var strings = workbook.SharedStringTablePart?.SharedStringTable?.Elements<SharedStringItem>()
            .Select(item => item.InnerText).ToArray() ?? [];
        var format = workbook.WorkbookStylesPart?.Stylesheet;
        var styles = format?.CellFormats?.Elements<CellFormat>().ToArray() ?? [];
        var numberFormats = format?.NumberingFormats?.Elements<NumberingFormat>().ToDictionary(
            item => item.NumberFormatId?.Value ?? 0, item => item.FormatCode?.Value ?? "") ?? [];
        using var sheetReader = OpenXmlReader.Create((WorksheetPart)workbook.GetPartById(sheetId));
        var rows = new List<RawRow>();
        var lastNumber = 0;
        while (sheetReader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (!sheetReader.IsStartElement || sheetReader.ElementType != typeof(Row)) continue;
            var row = sheetReader.LoadCurrentElement() as Row ?? throw new FormatError("invalid_file");
            var number = checked((int)(row.RowIndex?.Value ?? (uint)(lastNumber + 1)));
            lastNumber = number;
            var cells = new List<CellData?>();
            foreach (var cell in row.Elements<Cell>())
            {
                var value = ReadCell(cell, strings, styles, numberFormats);
                var index = CellIndex(cell.CellReference?.Value, cells.Count);
                if (value is null && index >= CatalogFileImportLimits.Columns) continue;
                if (index >= CatalogFileImportLimits.Columns)
                    throw new FormatError("too_many_columns");
                while (cells.Count <= index) cells.Add(null);
                cells[index] = value;
            }
            AddRow(rows, number, cells);
        }
        return new(names, selected.Name?.Value, rows);
    }

    private static CellData? ReadCell(Cell cell, string[] strings, CellFormat[] styles,
        Dictionary<uint, string> numberFormats)
    {
        if (cell.CellFormula is not null) return new("", Formula: true);
        var raw = cell.CellValue?.Text;
        if (cell.DataType?.Value == CellValues.InlineString)
            return new(cell.InlineString?.InnerText ?? "");
        if (raw is null) return null;
        if (cell.DataType?.Value == CellValues.SharedString)
        {
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                index < 0 || index >= strings.Length) throw new FormatError("invalid_file");
            return new(strings[index]);
        }
        if (cell.DataType?.Value == CellValues.Error) return new("", Formula: true);
        if (cell.DataType?.Value is { } type && type != CellValues.Number) return new(raw);
        if (cell.StyleIndex?.Value is { } styleIndex && styleIndex < styles.Length &&
            styles[styleIndex].NumberFormatId?.Value is { } formatId &&
            numberFormats.TryGetValue(formatId, out var format) && format.Length is > 1 and <= 64 &&
            format.All(character => character == '0') && raw.Length > 0 && raw.All(char.IsAsciiDigit))
            return new(raw.PadLeft(format.Length, '0'), Numeric: true);
        return new(raw, Numeric: true);
    }

    private static int CellIndex(string? reference, int fallback)
    {
        if (string.IsNullOrEmpty(reference)) return fallback;
        var index = 0;
        foreach (var letter in reference.TakeWhile(char.IsAsciiLetter))
        {
            index = 26 * index + char.ToUpperInvariant(letter) - 'A' + 1;
            if (index > CatalogFileImportLimits.Columns) return CatalogFileImportLimits.Columns;
        }
        return index == 0 ? throw new FormatError("invalid_file") : index - 1;
    }

    private static void AddRow(List<RawRow> rows, int number, IReadOnlyList<CellData?> cells)
    {
        if (!cells.Any(cell => cell is { Formula: true } || Clean(cell?.Text) is not null)) return;
        if (cells.Count > CatalogFileImportLimits.Columns) throw new FormatError("too_many_columns");
        if (rows.Count >= CatalogFileImportLimits.Rows + QuickBooksHeaderSearchRows)
            throw new FormatError("too_many_rows");
        rows.Add(new(number, cells));
    }
}
