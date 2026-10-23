using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Application.Companies;

public interface ITestCompanyTemplateCatalogue
{
    Task<IReadOnlyList<TestCompanyTemplateDto>> ListAsync(Guid companyId, CancellationToken ct);
}

public interface ITestCompanyPopulationExecutorRegistry
{
    ITestCompanyScenarioExecutor<PopulateTestCompanyRequest, TestCompanyRunDto> Resolve(string templateVersion);
}

// P08 must persist these completed coordinator checkpoints before invoking restoration.
// The population_run record on template_restore identifies the retained source baseline.
public static class TestCompanyTemplateRestorationStages
{
    public const string Participant = "template_population";
    public const string Restore = "template_restore";
    public const string Eligibility = "eligibility";
    public const string RemovedManagedData = "remove_managed_data";
}

public interface ITestCompanyTemplateRegistry
{
    IReadOnlyList<TestCompanyTemplateDefinition> Definitions { get; }
    TestCompanyTemplateDefinition Resolve(string version);
    PopulateTestCompanyRequest Normalize(PopulateTestCompanyRequest request);
}

// The canonical manifest pins the full fixture recipe, not a display name or mutable configuration.
// Changing any output rule requires a new definition/version and preservation of this executor.
public sealed class TestCompanyTemplateDefinition(string key, string name, string description, decimal openingCash,
    string customerPrefix, string supplierPrefix, string productPrefix, string catalogHeading,
    string revenueName, string revenueCategory, int paymentDays, decimal priceFloor, uint priceRange,
    IReadOnlyList<TestCompanyTemplateSizeDto> sizes)
{
    public string Version => key + "/1";
    public string Name { get; } = name;
    public string Description { get; } = description;
    public decimal OpeningCash { get; } = openingCash;
    public string CustomerPrefix { get; } = customerPrefix;
    public string SupplierPrefix { get; } = supplierPrefix;
    public string ProductPrefix { get; } = productPrefix;
    public string CatalogHeading { get; } = catalogHeading;
    public string RevenueName { get; } = revenueName;
    public string RevenueCategory { get; } = revenueCategory;
    public int PaymentDays { get; } = paymentDays;
    public IReadOnlyList<TestCompanyTemplateSizeDto> Sizes { get; } = Array.AsReadOnly(sizes.ToArray());
    public string Manifest => FormattableString.Invariant($"{Version};fixture-executor/1;{Name};{Description};cash={OpeningCash};{CustomerPrefix};{SupplierPrefix};{ProductPrefix};{CatalogHeading};{RevenueName};{RevenueCategory};net={PaymentDays};price={priceFloor}+sha256(seed:product:index)[0..8]%{priceRange};") +
        string.Join(";", Sizes.Select(s => FormattableString.Invariant($"{s.Size}:{s.Customers},{s.Suppliers},{s.Products},{s.History}"))) +
        ";finance_setup,master_data,product_catalog,history;neutral-chart:1000,1100,2000,3000,4000,5000;unverified-identity;draft-invoice:price;draft-bill:price/2;cash:alternating-price,-price/2;dates:evenly-spaced;opening-and-closing-balances;seed:int32;dates:2000-01-01..2100-12-31:366;scenarios:supplier_bill/1,customer_invoice/1";
    public TestCompanyDefinitionIdentity Identity => new(key, 1, TestCompanyPopulationTemplateV1.Hash(Manifest));
    public TestCompanyTemplateSizeDto Counts(string size) => Sizes.SingleOrDefault(s => s.Size == size)
        ?? throw new TestCompanyException(TestCompanyPopulationReasonCodes.Invalid, "Size must be small, medium, or large.");
    public decimal Price(int seed, string item) => priceFloor + Convert.ToUInt32(
        TestCompanyPopulationTemplateV1.Hash(seed.ToString(CultureInfo.InvariantCulture) + ":" + item)[..8], 16) % priceRange;
    public Guid Id(Guid company, long generation, string item) => new(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{company:N}:{Version}:{TestCompanyExecutionContext.Key(generation, item)}")).AsSpan(0, 16));
}

public sealed class TestCompanyTemplateRegistry : ITestCompanyTemplateRegistry
{
    public IReadOnlyList<TestCompanyTemplateDefinition> Definitions { get; } = Array.AsReadOnly(new[]
    {
        new TestCompanyTemplateDefinition("fictional-services", "Fictional services", "Consulting services with draft documents and independent historical cash activity.",
            42000m, "Fictional customer", "Fictional supplier", "Fictional service", "Fictional service catalog", "Service revenue", "consulting_revenue", 30, 100m, 1900,
            [new("small", 2, 2, 3, 5), new("medium", 5, 3, 5, 20), new("large", 10, 5, 8, 50)]),
        new TestCompanyTemplateDefinition("fictional-workshop", "Fictional repair workshop", "Repair packages, household customers and parts suppliers with a smaller cash reserve and fourteen-day terms.",
            18000m, "Fictional household", "Fictional parts supplier", "Fictional repair package", "Fictional repair package catalog", "Repair revenue", "consulting_revenue", 14, 250m, 750,
            [new("small", 3, 2, 4, 8), new("medium", 8, 4, 6, 24), new("large", 16, 6, 10, 60)])
    });
    public TestCompanyTemplateDefinition Resolve(string version) => Definitions.SingleOrDefault(d => d.Version == version)
        ?? throw new TestCompanyException(TestCompanyPopulationReasonCodes.Invalid, "Unknown immutable template version. Select an available catalogue version.");
    public PopulateTestCompanyRequest Normalize(PopulateTestCompanyRequest request)
    {
        var definition = Resolve(request.TemplateVersion);
        // Retain the original validation, bounds and normalisation for the R1 wire shape.
        var normalized = TestCompanyPopulationTemplateV1.Normalize(request with { TemplateVersion = TestCompanyPopulationTemplateV1.Version });
        _ = definition.Counts(normalized.Size);
        return normalized with { TemplateVersion = definition.Version };
    }
}
