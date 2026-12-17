using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Infrastructure.Products;

internal static partial class CatalogFileReader
{
    private sealed class ColumnLookup
    {
        private readonly ILookup<string, int> names;
        private readonly IReadOnlyList<CatalogFileImportColumn> headers;

        internal ColumnLookup(IReadOnlyList<CatalogFileImportColumn> headers)
        {
            this.headers = headers;
            names = headers.ToLookup(column => Normalize(column.Name), column => column.Index);
        }

        internal int Find(params string[] aliases)
        {
            foreach (var alias in aliases)
            {
                var candidates = names[Normalize(alias)];
                if (candidates.Count() == 1) return candidates.Single();
            }
            return -1;
        }

        internal int[] All(Func<string, bool> predicate) =>
            headers.Where(column => predicate(Normalize(column.Name))).Select(column => column.Index).ToArray();
    }

    private static Dictionary<string, int> DefaultMapping(string preset, ColumnLookup lookup)
    {
        var overrides = preset switch
        {
            "shopify" => new Dictionary<string, string[]>
            {
                ["productCode"] = ["URL handle", "Handle"], ["offeringCode"] = ["SKU", "Variant SKU"],
                ["name"] = ["Title"], ["description"] = ["Description", "Body (HTML)"],
                ["amount"] = ["Price", "Variant Price"],
                ["artworkUrl"] = ["Product image URL", "Image Src"]
            },
            "woocommerce" => new Dictionary<string, string[]>
            {
                ["productCode"] = ["SKU"], ["offeringCode"] = ["SKU"], ["name"] = ["Name"],
                ["description"] = ["Description", "Short description"], ["amount"] = ["Regular price", "regular_price"],
                ["artworkUrl"] = ["Images"]
            },
            "quickbooks" => new Dictionary<string, string[]>
            {
                ["productCode"] = ["SKU"], ["offeringCode"] = ["SKU"],
                ["name"] = ["Product/Service Name", "Products/Services Name", "Name"],
                ["description"] = ["Sales Description", "Description"],
                ["amount"] = ["Sales Price/Rate", "Sales Price", "Price/Rate", "Rate", "Price"]
            },
            _ => new Dictionary<string, string[]>()
        };
        var mappings = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (field, aliases) in GenericHeaders)
        {
            // Shopify's Type is the merchant's product category. WooCommerce's Type describes the export row.
            if (field == "productType" && preset is "shopify" or "woocommerce") continue;
            var chosen = lookup.Find(overrides.GetValueOrDefault(field) ?? aliases);
            if (chosen >= 0) mappings[field] = chosen;
        }
        return mappings;
    }

    private sealed record ResolvedRow(string? ProductCode, string? OfferingCode, string? Name, string? Type,
        string? Description, string? ArtworkUrl, IReadOnlyList<CatalogFileImportIssue> Issues, string? ProductName = null);

    private sealed class PresetRows
    {
        private readonly string preset;
        private readonly IReadOnlyDictionary<string, int> map;
        private readonly int handle;
        private readonly int parent;
        private readonly int itemId;
        private readonly int sku;
        private readonly int kind;
        private readonly int variantImage;
        private readonly int productImage;
        private readonly int shopifyPrice;
        private readonly int shopifyTitle;
        private readonly int shortDescription;
        private readonly int[] options;
        private readonly ILookup<string, RawRow> shopifyParents;
        private readonly ILookup<string, RawRow> wooParents;
        private readonly HashSet<string> wooReferencedParents;

        internal PresetRows(string preset, ColumnLookup lookup, IReadOnlyDictionary<string, int> map, IReadOnlyList<RawRow> rows)
        {
            this.preset = preset;
            this.map = map;
            handle = lookup.Find("URL handle", "Handle");
            variantImage = lookup.Find("Variant image URL", "Variant Image");
            productImage = lookup.Find("Product image URL", "Image Src", "Image position");
            shopifyPrice = lookup.Find("Price", "Variant Price");
            shopifyTitle = lookup.Find("Title");
            parent = lookup.Find("Parent", "Parent SKU", "Parent ID");
            itemId = lookup.Find("ID", "Product ID", "Item ID");
            sku = lookup.Find("SKU", "Variant SKU");
            kind = lookup.Find("Type", "Product type");
            shortDescription = lookup.Find("Short description");
            options = preset == "shopify" ? Enumerable.Range(1, 3)
                .Select(index => lookup.Find($"Option{index} Value", $"Option {index} Value")).Where(index => index >= 0).ToArray()
                : lookup.All(name => name.StartsWith("attribute", StringComparison.Ordinal) &&
                    (name.EndsWith("values", StringComparison.Ordinal) || name.EndsWith("value", StringComparison.Ordinal)));
            shopifyParents = rows.Where(row => row.TextAt(handle) is not null && Field(row, "name") is not null)
                .ToLookup(row => row.TextAt(handle)!, StringComparer.OrdinalIgnoreCase);
            wooParents = rows.Where(row => !IsVariation(row)).SelectMany(row => WooKeys(row).Select(key => (key, row)))
                .ToLookup(entry => entry.key, entry => entry.row, StringComparer.OrdinalIgnoreCase);
            wooReferencedParents = rows.Where(IsVariation).Select(row => row.TextAt(parent)).OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        internal ResolvedRow? Get(RawRow row) => preset switch
        {
            "shopify" => Shopify(row),
            "woocommerce" => WooCommerce(row),
            _ => Flat(row)
        };

        private string? Field(RawRow row, string field) => row.TextAt(map.GetValueOrDefault(field, -1));

        private ResolvedRow Flat(RawRow row)
        {
            var productCode = Field(row, "productCode");
            var offeringCode = Field(row, "offeringCode");
            var name = Field(row, "name");
            var type = ReadType(row, out var issues);
            if (preset == "quickbooks" && productCode is null && offeringCode is null && name is not null)
                productCode = GeneratedCode("QB", row.TextAt(itemId) ?? name);
            return new(productCode ?? offeringCode, offeringCode ?? productCode, name, type,
                Field(row, "description"), Field(row, "artworkUrl"), issues);
        }

        private ResolvedRow? Shopify(RawRow row)
        {
            var key = row.TextAt(handle);
            var name = Field(row, "name");
            var offering = Field(row, "offeringCode");
            var attributes = Options(row).Where(value => !value.Equals("Default Title", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (name is null && offering is null && attributes.Length == 0 && Field(row, "amount") is null &&
                row.TextAt(shopifyTitle) is null && row.TextAt(sku) is null && row.TextAt(shopifyPrice) is null &&
                (Field(row, "artworkUrl") is not null || row.TextAt(productImage) is not null)) return null;
            var parentRow = key is null ? null : shopifyParents[key].FirstOrDefault();
            name ??= parentRow is null ? null : Field(parentRow, "name");
            var productName = name;
            var productCode = Field(row, "productCode") ?? key ?? (name is null ? null : GeneratedCode("SHOPIFY", name));
            if (offering is null)
                offering = attributes.Length > 0 && productCode is not null
                    ? GeneratedCode("SHOPIFY", productCode + "\0" + string.Join("\0", attributes))
                    : productCode;
            if (name is not null && attributes.Length > 0) name += " — " + string.Join(" / ", attributes);
            var description = Field(row, "description") ?? (parentRow is null ? null : Field(parentRow, "description"));
            var artwork = row.TextAt(variantImage) ?? Field(row, "artworkUrl") ??
                (parentRow is null ? null : Field(parentRow, "artworkUrl"));
            var type = ReadType(row, out var issues);
            return new(productCode, offering, name, type ?? "product", SourceDescription(description), artwork, issues, productName);
        }

        private ResolvedRow? WooCommerce(RawRow row)
        {
            var exportType = WooType(row);
            var variation = IsVariation(row);
            if (exportType == "variable" && WooKeys(row).Any(wooReferencedParents.Contains)) return null;

            var issues = new List<CatalogFileImportIssue>();
            if (exportType is not ("" or "simple" or "external" or "variation"))
                issues.Add(new("unsupported_type", "productType"));

            var ownCode = Field(row, "productCode") ?? WooId(row);
            var offeringCode = Field(row, "offeringCode") ?? ownCode;
            var name = Field(row, "name");
            var productName = name;
            var description = Field(row, "description") ?? row.TextAt(shortDescription);
            var artwork = Field(row, "artworkUrl");
            var type = ReadType(row, out var typeIssues);
            issues.AddRange(typeIssues);
            if (variation)
            {
                var reference = row.TextAt(parent);
                var matches = reference is null ? [] : wooParents[reference].Distinct().ToArray();
                if (matches.Length != 1)
                    issues.Add(new("invalid_value", "productCode"));
                else
                {
                    var parentRow = matches[0];
                    var parentName = Field(parentRow, "name");
                    productName = parentName ?? name;
                    if (name is null || string.Equals(name, parentName, StringComparison.OrdinalIgnoreCase))
                    {
                        var attributes = Options(row).ToArray();
                        name = parentName is null || attributes.Length == 0 ? parentName :
                            parentName + " — " + string.Join(" / ", attributes);
                    }
                    var variantAttributes = Options(row).ToArray();
                    ownCode = Field(parentRow, "productCode") ?? WooId(parentRow);
                    offeringCode ??= ownCode is not null && variantAttributes.Length > 0
                        ? GeneratedCode("WOO", ownCode + "\0" + string.Join("\0", variantAttributes))
                        : null;
                    description ??= Field(parentRow, "description") ?? parentRow.TextAt(shortDescription);
                    artwork ??= Field(parentRow, "artworkUrl");
                }
            }
            if (artwork is not null) artwork = Clean(artwork.Split(',', 2)[0]);
            return new(ownCode, offeringCode, name, type ?? "product", SourceDescription(description), artwork, issues, productName);
        }

        private string[] Options(RawRow row) =>
            options.Select(row.TextAt).OfType<string>().ToArray();

        private string? ReadType(RawRow row, out IReadOnlyList<CatalogFileImportIssue> issues)
        {
            issues = [];
            var value = Field(row, "productType");
            var type = Normalize(value);
            if (type is "") return null;
            if (type is "product" or "physical" or "inventory" or "noninventory" or "goods" or "produkt" or "vara")
                return "product";
            if (type is "service" or "services" or "tjänst") return "service";
            issues = [new("unsupported_type", "productType")];
            return null;
        }

        private IEnumerable<string> WooKeys(RawRow row)
        {
            if (row.TextAt(sku) is { } code) yield return code;
            if (row.TextAt(itemId) is { } id)
            {
                yield return "id:" + id;
                yield return id;
            }
        }

        private string? WooId(RawRow row) =>
            row.TextAt(itemId) is { } id ? "WOO-" + id : null;

        private bool IsVariation(RawRow row) => WooType(row) == "variation";

        private string WooType(RawRow row) => Normalize(row.TextAt(kind)?.Split(',', 2)[0]);
    }
}
