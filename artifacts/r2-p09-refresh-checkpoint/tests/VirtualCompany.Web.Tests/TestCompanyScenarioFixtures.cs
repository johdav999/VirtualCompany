using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Web.Tests;

internal static class TestCompanyScenarioFixtures
{
    public static TestCompanyTemplateDto[] Templates => [Template("fictional-services", "Fictional services", 2), Template("fictional-workshop", "Fictional workshop", 3)];
    private static TestCompanyTemplateDto Template(string key, string name, int customers) => new(new(key, 1, "retained-template-hash"), key + "/1", name, "Description",
        int.MinValue, int.MaxValue, new(2000, 1, 1), new(2100, 12, 31), 366, 18000,
        [new("small", customers, 2, 4, 8)], ["Unpaid draft history; no financial completion"], [new("supplier_bill", 1, true, false, "email_policy_required")]);
    public static TestCompanySupplierScenarioDefinitionDto[] Scenarios =>
        new[] { "normal", "duplicate", "missing-reference", "high-value", "credit-note", "overdue" }.Select(x =>
            new TestCompanySupplierScenarioDefinitionDto(new("supplier-" + x, 1, "retained-scenario-hash"), x == "duplicate" ? "duplicate_review" : "approved_bill",
                x is "duplicate" or "credit-note" ? 1 : 5, 1, 1000000, "Current owner and controlled mailboxes required")).ToArray();
}
