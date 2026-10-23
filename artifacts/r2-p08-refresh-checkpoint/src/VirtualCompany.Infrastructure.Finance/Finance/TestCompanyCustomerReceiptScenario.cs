using VirtualCompany.Application.Companies;
using VirtualCompany.Shared.Contracts.Companies;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Infrastructure.Finance;

// Each finite scenario has its own immutable identity in P01's catalogue. The
// scheduler consumes the same typed command without owning any Finance policy.
public sealed class TestCompanyCustomerReceiptScenario(string scenario, TestCompanyCustomerScenarioService service, TimeProvider clock)
    : ITestCompanyScenarioExecutor<RunTestCompanyCustomerScenarioRequest, TestCompanyCustomerScenarioRunDto>,
      ITestCompanyScenarioDescriptor, ITestCompanyScheduledScenario
{
    public TestCompanyDefinitionIdentity Identity => TestCompanyCustomerScenarioService.Definition(scenario);
    public TestCompanyCapabilityDto Capability => new(scenario, 1, true, "native_issued_invoice_required");
    public async Task<TestCompanyCustomerScenarioRunDto> ExecuteAsync(TestCompanyExecutionEnvelope envelope, RunTestCompanyCustomerScenarioRequest p, CancellationToken ct)
    {
        if (p.Scenario != scenario || p.Generation != envelope.Generation) throw new TestCompanyException("customer_scenario_identity_mismatch", "Select the registered scenario and current generation.");
        return await service.StartAsync(envelope.CompanyId, p with { IdempotencyKey = envelope.BusinessKey }, ct);
    }
    private RunTestCompanyCustomerScenarioRequest Input(TestCompanyScheduleInput input) =>
        input is TestCompanyCustomerReceiptScheduleInput { Parameters: { } p } && p.Scenario == scenario ? p :
        throw new TestCompanyException("customer_schedule_input_invalid", "Select parameters for this customer scenario.");
    public int RecordCount(TestCompanyScheduleInput input) => Math.Max(1, Input(input).Receipts.Count);
    public async Task ValidateAsync(TestCompanyExecutionEnvelope envelope, TestCompanyScheduleInput input, CancellationToken ct) =>
        await service.ValidateScheduleAsync(envelope, Input(input), ct);
    async Task<Guid> ITestCompanyScheduledScenario.ExecuteAsync(TestCompanyExecutionEnvelope envelope, TestCompanyScheduleInput input, CancellationToken ct) =>
        (await ExecuteAsync(envelope, Input(input) with { BusinessDate = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime) }, ct)).Id;
}
