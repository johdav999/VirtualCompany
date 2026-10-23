using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Web.Services;

public sealed partial class TestCompanyApiClient
{
    public Task<IReadOnlyList<TestCompanySupplierScenarioDefinitionDto>> SupplierScenariosAsync(Guid companyId, CancellationToken ct = default) =>
        SendAsync<IReadOnlyList<TestCompanySupplierScenarioDefinitionDto>>(companyId, HttpMethod.Get, "supplier-scenarios/capabilities", null, ct);

    public Task<IReadOnlyList<TestCompanySupplierScenarioRunDto>> SupplierScenarioRunsAsync(Guid companyId, CancellationToken ct = default) =>
        SendAsync<IReadOnlyList<TestCompanySupplierScenarioRunDto>>(companyId, HttpMethod.Get, "supplier-scenarios", null, ct);

    public Task<TestCompanySupplierScenarioRunDto> SupplierScenarioRunAsync(Guid companyId, Guid runId, CancellationToken ct = default) =>
        SendAsync<TestCompanySupplierScenarioRunDto>(companyId, HttpMethod.Get, $"supplier-scenarios/{runId:D}", null, ct);

    public Task<TestCompanySupplierScenarioRunDto> RunSupplierScenarioAsync(Guid companyId, RunTestCompanySupplierScenarioRequest request, CancellationToken ct = default) =>
        SendAsync<TestCompanySupplierScenarioRunDto>(companyId, HttpMethod.Post, "supplier-scenarios", request, ct);
}
