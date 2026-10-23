using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class TestCompanyCustomerScheduledScenario(
    ITestCompanyScenarioExecutor<GenerateTestCompanyCustomerInvoicesRequest, TestCompanyCustomerInvoiceRunDto> executor,
    VirtualCompanyDbContext db, ITestCompanyCustomerInvoiceService invoices, ITestCompanyPolicyService policies) : ITestCompanyScheduledScenario
{
    public TestCompanyDefinitionIdentity Identity => executor.Identity;
    private static GenerateTestCompanyCustomerInvoicesRequest Input(TestCompanyScheduleInput input) =>
        input is TestCompanyCustomerScheduleInput { Parameters: { } p } ? p : throw new TestCompanyException("schedule_input_invalid", "Select customer invoice parameters.");
    public int RecordCount(TestCompanyScheduleInput input) => Input(input).Count;
    public async Task ValidateAsync(TestCompanyExecutionEnvelope envelope, TestCompanyScheduleInput input, CancellationToken ct)
    {
        var p = Input(input);
        if (!await db.FinanceCounterparties.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == envelope.CompanyId && x.Id == p.CustomerId && x.CounterpartyType == "customer", ct))
            throw new TestCompanyException("schedule_customer_unavailable", "Select a customer in this company.");
        // Consume ordinary setup/policy projections; the owning command still validates all invoice rules and mappings.
        if (p.StopAt == "delivery")
        {
            var setup = await invoices.SetupAsync(envelope.CompanyId, ct);
            var policy = await policies.GetAsync(envelope.CompanyId, ct);
            if (!policy.EmailReady || !setup.ApprovedRecipients.Contains(p.RecipientEmail, StringComparer.OrdinalIgnoreCase) ||
                !setup.Senders.Any(x => x.Id == p.SenderConnectionId) || !setup.Series.Any(x => x.Id == p.SeriesId) ||
                !setup.Periods.Any(x => x.Id == p.FiscalPeriodId) || !setup.VoucherSeries.Contains(p.VoucherSeriesCode) ||
                !policy.ApprovedConnections.Any(x => x.ConnectionId == p.SenderConnectionId && x.BindingCurrent))
                throw new TestCompanyException("schedule_delivery_unavailable", "Configure the current ordinary invoice delivery mappings and test email permissions first.");
        }
    }
    public async Task<Guid> ExecuteAsync(TestCompanyExecutionEnvelope envelope, TestCompanyScheduleInput input, CancellationToken ct) =>
        (await executor.ExecuteAsync(envelope, Input(input) with { IdempotencyKey = envelope.BusinessKey }, ct)).Id;
}
