using VirtualCompany.Application.Companies;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

public sealed class TestCompanySupplierScenarioExecutor(ITestCompanySupplierScenarioService service, ITestCompanyExecutionBoundary execution)
    : ITestCompanyScenarioExecutor<RunTestCompanySupplierScenarioRequest, TestCompanySupplierScenarioRunDto>
{
    public TestCompanyDefinitionIdentity Identity => new("supplier-scenarios", 1,
        TestCompanyPopulationTemplateV1.Hash("supplier-scenarios/1;normal;duplicate;missing-reference;high-value;credit-note;overdue"));
    public Task<TestCompanySupplierScenarioRunDto> ExecuteAsync(TestCompanyExecutionEnvelope envelope, RunTestCompanySupplierScenarioRequest parameters, CancellationToken ct)
    {
        if (envelope.Generation != parameters.Generation || envelope.BusinessKey != parameters.Input.IdempotencyKey)
            throw new TestCompanyException("test_company_supplier_invalid", "The occurrence envelope must retain the original scenario generation and request key.");
        return execution.ExecuteAsync(envelope, "generation", token => service.RunScenarioAsync(envelope.CompanyId, parameters, token), ct);
    }
}

public sealed class TestCompanySupplierScenarioDescriptor(string key) : ITestCompanyScenarioDescriptor
{
    public TestCompanyCapabilityDto Capability => new("supplier-" + key, 1, true, "controlled_email_and_ordinary_review_required");
}
