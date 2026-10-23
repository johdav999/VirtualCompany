using System.Text.Json.Serialization;

namespace VirtualCompany.Shared.Contracts.Companies;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RunTestCompanySupplierScenarioRequest(string Scenario, int Version, long Generation,
    SendTestCompanySupplierBillsRequest Input, decimal NetAmount, string? PurchaseReference = null,
    Guid? OriginalBillId = null);

public sealed record TestCompanySupplierScenarioDefinitionDto(TestCompanyDefinitionIdentity Identity,
    string ExpectedOutcome, int MaximumCount, decimal MinimumNetAmount, decimal MaximumNetAmount,
    string Prerequisites);

public sealed record TestCompanySupplierScenarioRunDto(TestCompanySupplierBillRunDto Run,
    TestCompanyDefinitionIdentity Identity, long Generation, string ExpectedOutcome,
    RunTestCompanySupplierScenarioRequest Parameters)
{
    public string ObservedOutcome { get; init; } = "queued";
}
