using System.Globalization;

namespace VirtualCompany.Infrastructure.Products;

internal static partial class CatalogFileReader
{
    [Flags]
    private enum DecimalFormat
    {
        Undetermined = 0,
        Point = 1,
        Comma = 2,
        Mixed = Point | Comma
    }

    private static readonly NumberFormatInfo PointDecimal = CultureInfo.GetCultureInfo("en-US").NumberFormat;
    private static readonly NumberFormatInfo CommaDecimal = CultureInfo.GetCultureInfo("de-DE").NumberFormat;
    private static readonly NumberFormatInfo SpacedPointDecimal = WithSpaceGrouping(PointDecimal);
    private static readonly NumberFormatInfo SpacedCommaDecimal = WithSpaceGrouping(CommaDecimal);

    private static NumberFormatInfo WithSpaceGrouping(NumberFormatInfo format)
    {
        var copy = (NumberFormatInfo)format.Clone();
        copy.NumberGroupSeparator = " ";
        return NumberFormatInfo.ReadOnly(copy);
    }

    private static DecimalFormat DetectPriceFormat(IEnumerable<CellData?> cells)
    {
        var format = DecimalFormat.Undetermined;
        foreach (var cell in cells)
        {
            if (cell is not { Numeric: false, Formula: false } || Clean(cell.Text) is not { } raw) continue;
            var (point, comma) = PriceInterpretations(raw);
            // Whole prices and values that fit both formats provide no evidence.
            if (point.HasValue == comma.HasValue) continue;
            format |= point.HasValue ? DecimalFormat.Point : DecimalFormat.Comma;
            if (format == DecimalFormat.Mixed) break;
        }
        return format;
    }

    private static (decimal? Price, string? Issue) ReadPrice(string raw, NumberFormatInfo? explicitFormat, DecimalFormat detected)
    {
        if (explicitFormat is not null)
            return (ParsePrice(raw, explicitFormat), null);

        var (point, comma) = PriceInterpretations(raw);
        if (point == comma) return (point, null);

        return detected switch
        {
            DecimalFormat.Point => (point, null),
            DecimalFormat.Comma => (comma, null),
            DecimalFormat.Mixed => (null, "mixed_number_format"),
            _ => (null, "ambiguous_number_format")
        };
    }

    private static (decimal? Point, decimal? Comma) PriceInterpretations(string raw) =>
        raw.IndexOfAny([' ', '\u00a0', '\u202f']) >= 0
            ? (ParsePrice(raw, SpacedPointDecimal), ParsePrice(raw, SpacedCommaDecimal))
            : (ParsePrice(raw, PointDecimal), ParsePrice(raw, CommaDecimal));

    private static decimal? ParsePrice(string raw, NumberFormatInfo format)
    {
        var separator = format.NumberGroupSeparator;
        if (separator.Any(char.IsWhiteSpace))
            raw = raw.Replace('\u00a0', ' ').Replace('\u202f', ' ').Replace(" ", separator);

        var whole = raw.Split(format.NumberDecimalSeparator, StringSplitOptions.None)[0].TrimStart('+', '-');
        if (separator.Length > 0 && whole.Contains(separator, StringComparison.Ordinal))
        {
            var groups = whole.Split(separator, StringSplitOptions.None);
            var expected = format.NumberGroupSizes.FirstOrDefault();
            if (expected == 0 || groups[0].Length < 1 || groups[0].Length > expected ||
                groups.Skip(1).Any(group => group.Length != expected)) return null;
        }

        return decimal.TryParse(raw, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint |
            NumberStyles.AllowThousands, format, out var amount) &&
            amount is >= 0 and < 100000000000000m && decimal.Round(amount, 4) == amount
            ? amount
            : null;
    }
}
