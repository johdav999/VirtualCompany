using VirtualCompany.Application.Companies;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class TestCompanyR1CustomerScenario(ITestCompanyCustomerInvoiceService invoices, ITestCompanyExecutionBoundary execution)
    : ITestCompanyScenarioExecutor<GenerateTestCompanyCustomerInvoicesRequest, TestCompanyCustomerInvoiceRunDto>, ITestCompanyScenarioDescriptor
{
    public TestCompanyDefinitionIdentity Identity => new("customer_invoice", 1,
        TestCompanyPopulationTemplateV1.Hash("customer-invoice/1;draft;ordinary-approval;issue;render;delivery"));
    public TestCompanyCapabilityDto Capability => new(Identity.Key, Identity.Version, true, "ordinary_approval_required");
    public Task<TestCompanyCustomerInvoiceRunDto> ExecuteAsync(TestCompanyExecutionEnvelope envelope, GenerateTestCompanyCustomerInvoicesRequest parameters, CancellationToken ct) =>
        execution.ExecuteAsync(envelope, "generation", token => invoices.GenerateAsync(envelope.CompanyId, parameters, token), ct);
}
