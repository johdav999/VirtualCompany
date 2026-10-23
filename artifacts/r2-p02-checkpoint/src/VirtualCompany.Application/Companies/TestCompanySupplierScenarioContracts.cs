using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Application.Companies;

public interface ITestCompanySupplierScenarioService
{
    Task<IReadOnlyList<TestCompanySupplierScenarioDefinitionDto>> CapabilitiesAsync(Guid companyId, CancellationToken ct);
    Task<TestCompanySupplierScenarioRunDto> RunScenarioAsync(Guid companyId, RunTestCompanySupplierScenarioRequest request, CancellationToken ct);
    Task<IReadOnlyList<TestCompanySupplierScenarioRunDto>> ListScenariosAsync(Guid companyId, CancellationToken ct);
    Task<TestCompanySupplierScenarioRunDto> GetScenarioAsync(Guid companyId, Guid runId, CancellationToken ct);
}
