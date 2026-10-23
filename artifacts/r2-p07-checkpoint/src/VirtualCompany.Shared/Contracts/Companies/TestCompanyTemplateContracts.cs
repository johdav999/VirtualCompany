namespace VirtualCompany.Shared.Contracts.Companies;

public sealed record TestCompanyTemplateSizeDto(string Size, int Customers, int Suppliers, int Products, int History);
public sealed record TestCompanyTemplateScenarioDto(string Key, int Version, bool Implemented, bool Ready, string ReasonCode);
public sealed record TestCompanyTemplateScenarioDefaultsDto(int SupplierInvoiceCount, int CustomerInvoiceCount,
    string CustomerStopAt, int PaymentTermDays, string DateBasis);
public sealed record TestCompanyTemplateDto(TestCompanyDefinitionIdentity Identity, string TemplateVersion, string Name,
    string Description, int MinimumSeed, int MaximumSeed, DateOnly EarliestDate, DateOnly LatestDate,
    int MaximumWindowDays, decimal OpeningCash, IReadOnlyList<TestCompanyTemplateSizeDto> Sizes,
    IReadOnlyList<string> StartingData, IReadOnlyList<TestCompanyTemplateScenarioDto> Scenarios)
{
    public TestCompanyTemplateScenarioDefaultsDto ScenarioDefaults { get; init; } = new(1, 1, "draft", 30, "explicit_business_date");
}
