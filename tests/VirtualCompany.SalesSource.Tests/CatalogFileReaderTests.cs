using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using VirtualCompany.Infrastructure.Products;
using VirtualCompany.Shared.Contracts.Products;
using Xunit;
using OpenXml = DocumentFormat.OpenXml;

namespace VirtualCompany.SalesSource.Tests;

public sealed class CatalogFileReaderTests
{
    [Fact]
    public void Generic_csv_preserves_identifiers_and_mapped_localized_values()
    {
        var result = Read("""
            Kod;Produktnamn;Beskrivning;Pris
            0017;Blå mugg;"Första raden
            Andra raden";"123,45"
            """, new(NumberCulture: "sv-SE", Currency: "SEK", TaxBasis: "inclusive",
                Mapping: new Dictionary<string, int> { ["productCode"] = 0 }));
        var row = Assert.Single(result.Rows);
        Assert.Empty(result.Issues);
        Assert.Empty(row.Issues);
        Assert.Equal("0017", row.ProductCode);
        Assert.Equal("0017", row.OfferingCode);
        Assert.Equal(123.45m, row.Amount);
        Assert.Equal("SEK", row.Currency);
        Assert.Contains("Andra raden", row.Description);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Shopify_imports_legacy_and_current_variants_without_image_duplicates(bool legacy)
    {
        var header = legacy
            ? "Handle,Title,Body (HTML),Option1 Value,Variant SKU,Variant Price,Image Src"
            : "URL handle,Title,Description,Option1 value,SKU,Price,Product image URL";
        var result = Read(header + """

            winter-hat,Winter hat,<p>Warm &amp; woolly</p>,Blue,007,12.5,https://example.com/blue.png
            winter-hat,,,Red,,13,
            winter-hat,,,,,,https://example.com/detail.png
            """, new("shopify", Currency: "USD", TaxBasis: "exclusive"));
        Assert.Empty(result.Issues);
        Assert.Equal(2, result.Rows.Count);
        Assert.All(result.Rows, row => Assert.Empty(row.Issues));
        Assert.Equal("007", result.Rows[0].OfferingCode);
        Assert.All(result.Rows, row => Assert.Equal("winter-hat", row.ProductCode));
        Assert.Equal("Winter hat — Red", result.Rows[1].Name);
        Assert.All(result.Rows, row => Assert.Equal("Winter hat", row.ProductName));
        Assert.Equal("Warm & woolly", result.Rows[1].Description);
        Assert.StartsWith("SHOPIFY-", result.Rows[1].OfferingCode);

        var noImages = Read(header + """

            winter-hat,Winter hat,,,007,12.5,https://example.com/blue.png
            winter-hat,,,,,,https://example.com/detail.png
            """, new("shopify", Currency: "USD", TaxBasis: "exclusive",
                Mapping: new Dictionary<string, int> { ["artworkUrl"] = -1 }));
        Assert.Null(Assert.Single(noImages.Rows).ArtworkUrl);
    }

    [Fact]
    public void WooCommerce_uses_parent_facts_and_variant_price_and_sku()
    {
        var result = Read("""
            ID,Type,SKU,Name,Regular price,Sale price,Parent,Attribute 1 value(s),Description,Images
            90,variable,COAT,Coat,,,,,"Warm coat","https://example.com/main.png, https://example.com/other.png"
            91,variation,0011,Coat,300,200,id:90,Blue,,
            92,variation,0012,Coat,350,,COAT,Red,,
            """, new("woocommerce", Currency: "EUR", TaxBasis: "inclusive"));
        Assert.Empty(result.Issues);
        Assert.Equal(2, result.Rows.Count);
        Assert.All(result.Rows, row => Assert.Empty(row.Issues));
        Assert.Equal("COAT", result.Rows[0].ProductCode);
        Assert.Equal("0011", result.Rows[0].OfferingCode);
        Assert.Equal("Coat — Blue", result.Rows[0].Name);
        Assert.Equal("Coat", result.Rows[0].ProductName);
        Assert.Equal("https://example.com/main.png", result.Rows[0].ArtworkUrl);
        Assert.Equal(300m, result.Rows[0].Amount);
    }

    [Fact]
    public void QuickBooks_workbook_supports_sheet_selection_and_distinguishes_products_and_services()
    {
        using var workbook = Workbook();
        var result = CatalogFileReader.Read(workbook, "Products.xlsx",
            new("quickbooks", Sheet: "Items", NumberCulture: "sv-SE", Currency: "GBP", TaxBasis: "exclusive",
                Mapping: new Dictionary<string, int> { ["amount"] = 3 }), default);
        Assert.Empty(result.Issues);
        Assert.Equal(new[] { "Notes", "Items" }, result.Sheets);
        Assert.Equal("Items", result.Sheet);
        Assert.Equal(2, result.Rows.Count);
        Assert.All(result.Rows, row => Assert.Empty(row.Issues));
        Assert.Equal("00042", result.Rows[0].ProductCode);
        Assert.Equal(48.50m, result.Rows[0].Amount);
        Assert.Equal("product", result.Rows[0].ProductType);
        Assert.Equal("service", result.Rows[1].ProductType);
        Assert.StartsWith("QB-", result.Rows[1].ProductCode);
        Assert.Null(result.Rows[1].PriceType);
    }

    [Fact]
    public void Decimal_points_are_detected_with_a_swedish_interface()
    {
        var savedCulture = CultureInfo.CurrentCulture;
        var savedUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("sv-SE");
            var result = Read("""
                SKU,Name,Price,Currency,Tax basis
                TEST-GN-PAWS,Paws,4.00,EUR,exclusive
                TEST-GN-KAIROX,Kairox Overdrive,5.00,EUR,exclusive
                TEST-GN-MAGNI,Magni,4.00,EUR,exclusive
                TEST-GN-CAFE,Steam & Sunshine,,,
                """, new());
            Assert.Empty(result.Issues);
            Assert.All(result.Rows, row => Assert.Empty(row.Issues));
            Assert.Equal(new decimal?[] { 4m, 5m, 4m, null }, result.Rows.Select(row => row.Amount));
        }
        finally
        {
            CultureInfo.CurrentCulture = savedCulture;
            CultureInfo.CurrentUICulture = savedUiCulture;
        }
    }

    [Theory]
    [InlineData("12.50", "1,234.56", "1.234", 1.234)]
    [InlineData("12,50", "1.234,56", "1.234", 1234)]
    [InlineData("12,50", "1\u202f234,56", "1,234", 1.234)]
    public void File_decimal_evidence_resolves_grouped_and_ambiguous_prices(
        string clearPrice, string groupedPrice, string ambiguousPrice, double expectedAmbiguous)
    {
        var result = Read($"""
            SKU;Name;Price
            001;Ambiguous;{ambiguousPrice}
            002;Grouping;{groupedPrice}
            003;Clear;{clearPrice}
            """, new());
        Assert.Empty(result.Issues);
        Assert.All(result.Rows, row => Assert.Empty(row.Issues));
        Assert.Equal(new decimal?[] { (decimal)expectedAmbiguous, 1234.56m, 12.50m },
            result.Rows.Select(row => row.Amount));
    }

    [Fact]
    public void Ambiguous_prices_require_a_format_and_explicit_selection_resolves_them()
    {
        const string csv = "SKU;Name;Price\n001;Ambiguous;1,234\n002;Whole;10";
        var result = Read(csv, new());
        Assert.Equal("ambiguous_number_format", Assert.Single(result.Rows[0].Issues).Code);
        Assert.Null(result.Rows[0].Amount);
        Assert.Equal(10m, result.Rows[1].Amount);

        Assert.Equal(1234m, Read(csv, new(NumberCulture: "en-US")).Rows[0].Amount);
        Assert.Equal(1.234m, Read(csv, new(NumberCulture: "sv-SE")).Rows[0].Amount);
    }

    [Fact]
    public void Mixed_decimal_formats_block_prices_that_depend_on_the_separator()
    {
        var result = Read("SKU;Name;Price\n001;Point;4.00\n002;Comma;5,00\n003;Whole;6", new());
        Assert.All(result.Rows.Take(2), row =>
        {
            Assert.Equal("mixed_number_format", Assert.Single(row.Issues).Code);
            Assert.Null(row.Amount);
        });
        Assert.Equal(6m, result.Rows[2].Amount);
    }

    [Fact]
    public void Decimal_mismatches_and_duplicates_are_visible_instead_of_guessing()
    {
        var result = Read("""
            SKU,Name,Price
            01,First,"12,50"
            01,Second,15
            """, new(NumberCulture: "en-US", Currency: "USD", TaxBasis: "exclusive"));
        Assert.Contains(result.Rows[0].Issues, issue => issue.Code == "invalid_price");
        Assert.All(result.Rows, row => Assert.Contains(row.Issues, issue => issue.Code == "duplicate_code"));
        Assert.Null(result.Rows[0].Amount);
        var unquotedDecimal = Read("SKU,Name,Price\n01,Widget,12,50", new(Currency: "USD", TaxBasis: "exclusive"));
        Assert.Contains(Assert.Single(unquotedDecimal.Rows).Issues, issue => issue.Code == "invalid_value");
    }

    [Fact]
    public void Formula_cells_and_large_files_are_rejected()
    {
        using var workbook = Workbook(formula: true);
        var result = CatalogFileReader.Read(workbook, "Products.xlsx",
            new("quickbooks", Sheet: "Items", Currency: "GBP", TaxBasis: "exclusive"), default);
        Assert.Contains(result.Rows[0].Issues, issue => issue is { Code: "invalid_value", Field: "amount" });
        Assert.Null(result.Rows[0].Amount);
        using var oversized = new MemoryStream(new byte[CatalogFileImportLimits.FileBytes + 1]);
        var rejected = CatalogFileReader.Read(oversized, "Products.csv", new(), default);
        Assert.Equal("file_too_large", Assert.Single(rejected.Issues).Code);
        using var malformed = new MemoryStream(Encoding.UTF8.GetBytes("invalid XLSX contents"));
        Assert.Equal("invalid_file", Assert.Single(CatalogFileReader.Read(malformed, "Products.xlsx", new(), default).Issues).Code);
    }

    [Fact]
    public void Selected_mapping_can_remove_a_preset_match()
    {
        var result = Read("SKU,Name,Price\n001,Widget,125", new(Mapping: new Dictionary<string, int> { ["amount"] = -1 }));
        var row = Assert.Single(result.Rows);
        Assert.Empty(row.Issues);
        Assert.Null(row.Amount);
        Assert.False(result.Mapping.ContainsKey("amount"));
    }

    private static CatalogFileReadResult Read(string data, CatalogFileImportOptions options)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(data));
        return CatalogFileReader.Read(stream, "products.csv", options, default);
    }

    private static MemoryStream Workbook(bool formula = false)
    {
        var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, OpenXml.SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook(new Sheets());
            AddSheet("Notes", 1, new Row(Text("A1", "Some notes")));
            var price = new Cell { CellReference = "D3", CellValue = new CellValue("48.50") };
            if (formula) price.CellFormula = new CellFormula("1+2");
            AddSheet("Items", 2,
                new Row(Text("A1", "Products and Services")) { RowIndex = 1U },
                new Row(Text("A2", "Product/Service Name"), Text("B2", "SKU"), Text("C2", "Type"),
                    Text("D2", "Sales Price/Rate"), Text("E2", "Sales description")) { RowIndex = 2U },
                new Row(Text("A3", "Cable"), Text("B3", "00042"), Text("C3", "Inventory"), price,
                    Text("E3", "USB cable")) { RowIndex = 3U },
                new Row(Text("A4", "Repair"), Text("C4", "Service")) { RowIndex = 4U });

            void AddSheet(string name, uint id, params Row[] rows)
            {
                var part = workbook.AddNewPart<WorksheetPart>();
                part.Worksheet = new Worksheet(new SheetData(rows));
                workbook.Workbook.Sheets!.Append(new Sheet { Name = name, SheetId = id, Id = workbook.GetIdOfPart(part) });
            }
        }
        stream.Position = 0;
        return stream;
    }

    private static Cell Text(string reference, string value) =>
        new() { CellReference = reference, DataType = CellValues.InlineString, InlineString = new InlineString(new Text(value)) };
}
