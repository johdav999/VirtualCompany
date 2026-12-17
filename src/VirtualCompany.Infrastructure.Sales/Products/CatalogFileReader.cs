using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using DocumentFormat.OpenXml.Packaging;
using Microsoft.VisualBasic.FileIO;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Infrastructure.Products;

internal static partial class CatalogFileReader
{
    private const int QuickBooksHeaderSearchRows = 20;

    private static readonly Dictionary<string, string[]> GenericHeaders = new(StringComparer.Ordinal)
    {
        ["productCode"] = ["Product code", "Item code", "SKU", "Artikelnummer", "Produktkod", "Artikelkod"],
        ["offeringCode"] = ["Offering code", "Variant SKU", "Variant code", "Erbjudandekod", "Variantkod"],
        ["name"] = ["Name", "Product name", "Title", "Item name", "Product/Service Name", "Namn", "Produktnamn", "Artikelnamn", "Benämning"],
        ["productType"] = ["Product type", "Item type", "Type", "Produkttyp", "Typ"],
        ["description"] = ["Description", "Sales description", "Beskrivning", "Produktbeskrivning"],
        ["unit"] = ["Unit", "Unit of measure", "Enhet"],
        ["priceType"] = ["Price type", "Pristyp"],
        ["amount"] = ["Price", "Sales price", "Amount", "Unit price", "Pris", "Försäljningspris", "Belopp"],
        ["currency"] = ["Currency", "Valuta"],
        ["taxBasis"] = ["Tax basis", "Prices include tax", "Momsgrund", "Moms ingår"],
        ["artworkUrl"] = ["Image URL", "Artwork URL", "Image", "Bildlänk", "Bildadress"]
    };

    internal static CatalogFileReadResult Read(Stream stream, string fileName, CatalogFileImportOptions options, CancellationToken ct)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension is not (".csv" or ".xlsx")) return Error("invalid_file");
        var preset = options.Preset;
        if (preset is not ("generic" or "shopify" or "woocommerce" or "quickbooks") ||
            Clean(options.Currency) is { } currency && !ValidCurrency(currency) ||
            Clean(options.TaxBasis) is { } taxBasis && TaxBasis(taxBasis) is null)
            return Error("invalid_options");
        NumberFormatInfo? numberFormat;
        try { numberFormat = Clean(options.NumberCulture) is { } name ? CultureInfo.GetCultureInfo(name).NumberFormat : null; }
        catch (CultureNotFoundException) { return Error("invalid_options"); }

        try
        {
            using var input = Buffer(stream, ct);
            if (input.Length == 0) return Error("empty_file");
            var table = extension == ".csv" ? ReadCsv(input, ct) : ReadWorkbook(input, Clean(options.Sheet), ct);
            return Map(table, preset, options, numberFormat, ct);
        }
        catch (FormatError ex) { return Error(ex.Code); }
        catch (Exception ex) when (ex is MalformedLineException or OpenXmlPackageException or IOException or
            InvalidDataException or XmlException or DecoderFallbackException or FormatException or ArgumentException or
            InvalidOperationException or NotSupportedException or OverflowException)
        {
            return Error("invalid_file");
        }
    }

    private static CatalogFileReadResult Error(string code) =>
        new([], null, [], new Dictionary<string, int>(), [], [new(code)]);

    private static CatalogFileReadResult Map(Table table, string preset, CatalogFileImportOptions options,
        NumberFormatInfo? numberFormat, CancellationToken ct)
    {
        if (table.Error is { } tableError)
            return Error(tableError) with { Sheets = table.Sheets, Sheet = table.Sheet };
        if (table.Rows.Count == 0)
            return Error("empty_file") with { Sheets = table.Sheets, Sheet = table.Sheet };
        var headerIndex = 0;
        if (preset == "quickbooks")
        {
            var header = table.Rows.Take(QuickBooksHeaderSearchRows).FirstOrDefault(candidate =>
                candidate.Cells.Any(cell => Normalize(cell?.Text) is "productservicename" or "productsservicesname") ||
                candidate.Cells.Any(cell => Normalize(cell?.Text) == "name") &&
                candidate.Cells.Any(cell => Normalize(cell?.Text) is "sku" or "salesprice" or "salesdescription"));
            if (header is not null)
                while (table.Rows[headerIndex] != header) headerIndex++;
        }
        var headers = table.Rows[headerIndex].Cells.Select((cell, index) =>
            new CatalogFileImportColumn(index, cell?.Formula == true ? "" : Clean(cell?.Text) ?? "")).ToArray();
        var rows = table.Rows.Skip(headerIndex + 1).ToArray();
        var lookup = new ColumnLookup(headers);
        var mappings = DefaultMapping(preset, lookup);
        var result = new CatalogFileReadResult(table.Sheets, table.Sheet, headers, mappings, [], []);
        if (options.Mapping is not null)
        {
            foreach (var (field, index) in options.Mapping)
            {
                if (!GenericHeaders.ContainsKey(field) || index < -1 || index >= headers.Length)
                    return result with { Issues = [new("invalid_mapping")] };
                if (index == -1) mappings.Remove(field);
                else mappings[field] = index;
            }
        }
        if (rows.Length == 0) return result with { Issues = [new("empty_file")] };
        if (rows.Length > CatalogFileImportLimits.Rows) return result with { Issues = [new("too_many_rows")] };

        var sources = new PresetRows(preset, lookup, mappings, rows);
        if (!mappings.ContainsKey("name") || preset == "generic" && !mappings.ContainsKey("productCode") &&
            !mappings.ContainsKey("offeringCode"))
            return result with { Issues = [new("missing_columns")] };

        var candidates = new List<(RawRow Row, ResolvedRow Source)>();
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (sources.Get(row) is { } resolved) candidates.Add((row, resolved));
        }
        if (candidates.Count == 0) return result with { Issues = [new("empty_file")] };

        var amountColumn = mappings.GetValueOrDefault("amount", -1);
        var detected = numberFormat is null && amountColumn >= 0
            ? DetectPriceFormat(candidates.Where(candidate => !HasExtraCells(candidate.Row, headers.Length))
                .Select(candidate => candidate.Row.At(amountColumn)))
            : DecimalFormat.Undetermined;
        var parsed = new List<CatalogFileRow>(candidates.Count);
        foreach (var (row, source) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var mapped = MapRow(row, source, mappings, options, numberFormat, detected);
            if (HasExtraCells(row, headers.Length))
                mapped = mapped with { Issues = [.. mapped.Issues, new("invalid_value")] };
            parsed.Add(mapped);
        }
        var duplicates = parsed.Where(row => row.OfferingCode is not null)
            .GroupBy(row => row.OfferingCode!, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return result with
        {
            Rows = parsed.Select(row => row.OfferingCode is { } code && duplicates.Contains(code)
                ? row with { Issues = [.. row.Issues, new("duplicate_code", "offeringCode")] }
                : row).ToArray()
        };
    }

    private static bool HasExtraCells(RawRow row, int width) =>
        row.Cells.Skip(width).Any(cell => cell is { Formula: true } || Clean(cell?.Text) is not null);

    private static CatalogFileRow MapRow(RawRow row, ResolvedRow source, Dictionary<string, int> map,
        CatalogFileImportOptions options, NumberFormatInfo? numberFormat, DecimalFormat detected)
    {
        string? Value(string field) => row.TextAt(map.GetValueOrDefault(field, -1));
        var issues = new List<CatalogFileImportIssue>(source.Issues);
        foreach (var (field, index) in map)
            if (row.At(index)?.Formula == true) issues.Add(new("invalid_value", field));

        var type = source.Type;
        var priceType = Normalize(Value("priceType")) switch
        {
            "" => null,
            "fixed" or "fast" or "fastpris" => "fixed",
            "free" or "gratis" => "free",
            "quote" or "quoterequired" or "offert" => "quote",
            _ => "invalid"
        };
        var currency = (Value("currency") ?? Clean(options.Currency))?.ToUpperInvariant();
        var rawTax = Value("taxBasis") ?? Clean(options.TaxBasis);
        var taxBasis = rawTax is null ? null : TaxBasis(rawTax);
        decimal? amount = null;
        if (Value("amount") is { } rawAmount)
        {
            var numeric = row.At(map.GetValueOrDefault("amount", -1))?.Numeric == true;
            var (parsedPrice, issue) = ReadPrice(rawAmount, numeric ? NumberFormatInfo.InvariantInfo : numberFormat, detected);
            if (issue is not null)
                issues.Add(new(issue, "amount"));
            else if (parsedPrice is not { } value ||
                priceType is "quote" or "invalid" || priceType == "free" && value > 0 || priceType == "fixed" && value == 0)
                issues.Add(new("invalid_price", "amount"));
            else if (value == 0) priceType = "free";
            else
            {
                priceType = "fixed";
                amount = value;
            }
        }
        else if (priceType is "fixed" or "invalid")
            issues.Add(new("invalid_price", "amount"));
        if (priceType == "fixed")
        {
            if (currency is not null && !ValidCurrency(currency)) issues.Add(new("invalid_value", "currency"));
            if (rawTax is not null && taxBasis is null) issues.Add(new("invalid_value", "taxBasis"));
        }
        else
        {
            currency = null;
            taxBasis = null;
        }

        var unit = Value("unit");
        var artwork = source.ArtworkUrl;
        Validate(source.ProductCode, 64, "productCode", true);
        Validate(source.OfferingCode, 64, "offeringCode", true);
        Validate(source.Name, 200, "name", true);
        Validate(source.ProductName, 200, "name");
        Validate(source.Description, 4000, "description");
        Validate(unit, 80, "unit");
        if (artwork is not null && (artwork.Length > 2048 || !Uri.TryCreate(artwork, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" || uri.UserInfo.Length != 0 || string.IsNullOrEmpty(uri.Host)))
            issues.Add(new("invalid_artwork", "artworkUrl"));
        return new(row.Number, source.ProductCode, source.OfferingCode, source.Name, type,
            source.Description, unit, priceType, amount, currency, taxBasis, artwork, issues, source.ProductName);

        void Validate(string? value, int limit, string field, bool required = false)
        {
            if (required && value is null) issues.Add(new("required", field));
            else if (value?.Length > limit || value?.Contains('\0') == true) issues.Add(new("invalid_value", field));
        }
    }

    private static string? TaxBasis(string raw) => Normalize(raw) switch
    {
        "inclusive" or "incl" or "includingtax" or "taxinclusive" or "inklmoms" or "ja" or "yes" or "true" => "inclusive",
        "exclusive" or "excl" or "excludingtax" or "taxexclusive" or "exklmoms" or "nej" or "no" or "false" => "exclusive",
        _ => null
    };

    private static bool ValidCurrency(string value) => value.Length == 3 && value.All(char.IsAsciiLetter);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Normalize(string? value) => string.Concat((value ?? "").Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static string GeneratedCode(string prefix, string value) =>
        $"{prefix}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.Trim().ToUpperInvariant())))[..24]}";

    private static string? SourceDescription(string? value) => value is null ? null :
        Clean(WebUtility.HtmlDecode(Regex.Replace(value, "<[^>]*>", " ", RegexOptions.NonBacktracking)));
}
