using VirtualCompany.Application.Companies;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

public sealed class TestCompanyR1PopulationScenario(ITestCompanyPopulationService population, ITestCompanyExecutionBoundary execution, ITestCompanyTemplateRegistry templates)
    : ITestCompanyScenarioExecutor<PopulateTestCompanyRequest, TestCompanyRunDto>, ITestCompanyScenarioDescriptor
{
    public TestCompanyDefinitionIdentity Identity => templates.Resolve(TestCompanyPopulationTemplateV1.Version).Identity;
    public TestCompanyCapabilityDto Capability => new(Identity.Key, Identity.Version, true, "implemented");
    public Task<TestCompanyRunDto> ExecuteAsync(TestCompanyExecutionEnvelope envelope, PopulateTestCompanyRequest parameters, CancellationToken ct)
    {
        if (parameters.TemplateVersion != TestCompanyPopulationTemplateV1.Version) throw new TestCompanyException(TestCompanyPopulationReasonCodes.Invalid, "This executor requires fictional-services/1.");
        return execution.ExecuteAsync(envelope, "generation", token => population.PopulateAsync(envelope.CompanyId, parameters, token), ct);
    }
}

public sealed class TestCompanyR1SupplierScenario(ITestCompanySupplierBillService supplier, ITestCompanyExecutionBoundary execution)
    : ITestCompanyScenarioExecutor<SendTestCompanySupplierBillsRequest, TestCompanySupplierBillRunDto>, ITestCompanyScenarioDescriptor
{
    public TestCompanyDefinitionIdentity Identity => new("supplier_bill", 1,
        TestCompanyPopulationTemplateV1.Hash("supplier-invoice/1;normal;pdf;approved-mailbox;ordinary-ingestion"));
    public TestCompanyCapabilityDto Capability => new(Identity.Key, Identity.Version, true, "email_policy_required");
    public Task<TestCompanySupplierBillRunDto> ExecuteAsync(TestCompanyExecutionEnvelope envelope, SendTestCompanySupplierBillsRequest parameters, CancellationToken ct) =>
        execution.ExecuteAsync(envelope, "generation", token => supplier.SendAsync(envelope.CompanyId, parameters, token), ct);
}
