using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Application.Finance;

public interface ITestCompanyCustomerScenarioService
{
    Task<TestCompanyCustomerScenarioSetupDto> SetupAsync(Guid companyId, CancellationToken ct);
    Task<TestCompanyCustomerScenarioRunDto> StartAsync(Guid companyId, RunTestCompanyCustomerScenarioRequest request, CancellationToken ct);
    Task<TestCompanyCustomerScenarioRunDto> GetAsync(Guid companyId, Guid runId, CancellationToken ct);
    Task<IReadOnlyList<TestCompanyCustomerScenarioRunDto>> ListAsync(Guid companyId, CancellationToken ct);
    Task<TestCompanyCustomerScenarioRunDto> ResumeAsync(Guid companyId, Guid runId, CancellationToken ct);
}
public sealed record TestCompanyCustomerScenarioRequestedMessage(Guid CompanyId, Guid RunId, long Generation)
{
    public const string Topic = "company.test_customer_scenario.requested";
}
public interface ITestCompanyCustomerScenarioDispatcher
{
    Task ProcessAsync(TestCompanyCustomerScenarioRequestedMessage message, CancellationToken ct);
}
