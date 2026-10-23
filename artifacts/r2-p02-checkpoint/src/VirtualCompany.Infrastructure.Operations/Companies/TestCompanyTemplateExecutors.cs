using VirtualCompany.Application.Companies;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

public sealed class TestCompanyWorkshopPopulationScenario(ITestCompanyPopulationService population,
    ITestCompanyExecutionBoundary execution, ITestCompanyTemplateRegistry templates)
    : ITestCompanyScenarioExecutor<PopulateTestCompanyRequest, TestCompanyRunDto>, ITestCompanyScenarioDescriptor
{
    public TestCompanyDefinitionIdentity Identity => templates.Resolve("fictional-workshop/1").Identity;
    public TestCompanyCapabilityDto Capability => new(Identity.Key, Identity.Version, true, "implemented");
    public Task<TestCompanyRunDto> ExecuteAsync(TestCompanyExecutionEnvelope envelope, PopulateTestCompanyRequest parameters, CancellationToken ct)
    {
        if (parameters.TemplateVersion != "fictional-workshop/1") throw new TestCompanyException(TestCompanyPopulationReasonCodes.Invalid, "This executor requires fictional-workshop/1.");
        return execution.ExecuteAsync(envelope, "generation", token => population.PopulateAsync(envelope.CompanyId, parameters, token), ct);
    }
}

public sealed class TestCompanyPopulationExecutorRegistry(ITestCompanyTemplateRegistry templates,
    IEnumerable<ITestCompanyScenarioExecutor<PopulateTestCompanyRequest, TestCompanyRunDto>> executors) : ITestCompanyPopulationExecutorRegistry
{
    public ITestCompanyScenarioExecutor<PopulateTestCompanyRequest, TestCompanyRunDto> Resolve(string templateVersion)
    {
        var identity = templates.Resolve(templateVersion).Identity;
        return executors.Single(x => x.Identity == identity);
    }
}
