using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

public sealed class TestCompanySupplierScheduledScenario(
    ITestCompanyScenarioExecutor<SendTestCompanySupplierBillsRequest, TestCompanySupplierBillRunDto> executor,
    ITestCompanySupplierMailboxGateway gateway, VirtualCompanyDbContext db) : ITestCompanyScheduledScenario
{
    public TestCompanyDefinitionIdentity Identity => executor.Identity;
    private static SendTestCompanySupplierBillsRequest Input(TestCompanyScheduleInput input) =>
        input is TestCompanySupplierScheduleInput { Parameters: { } p } ? p : throw new TestCompanyException("schedule_input_invalid", "Select supplier invoice parameters.");
    public int RecordCount(TestCompanyScheduleInput input) => Input(input).Count;
    public async Task ValidateAsync(TestCompanyExecutionEnvelope envelope, TestCompanyScheduleInput input, CancellationToken ct)
    {
        var p = Input(input);
        var company = await db.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == envelope.CompanyId, ct);
        if (p.Currency != company.Currency) throw new TestCompanyException("schedule_input_invalid", "Use the company's currency.");
        var sender = await db.MailboxConnections.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == envelope.CompanyId && x.Id == p.SenderConnectionId, ct);
        var receiver = await db.MailboxConnections.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == envelope.CompanyId && x.Id == p.ReceivingConnectionId, ct);
        if (sender is null || receiver is null) throw new TestCompanyException("schedule_mailbox_unavailable", "Both mailbox connections must belong to this company.");
        try
        {
            await gateway.ValidateAsync(envelope.CompanyId, envelope.ActorUserId,
                p with { SenderAddress = sender.EmailAddress, ReceivingAddress = receiver.EmailAddress, BuyerName = company.Name }, ct);
        }
        catch (MailboxProviderExecutionException ex)
        { throw new TestCompanyException(ex.Code, "The controlled mailboxes or test email permissions are not ready. Review the connections and current policy before starting activity."); }
    }
    public async Task<Guid> ExecuteAsync(TestCompanyExecutionEnvelope envelope, TestCompanyScheduleInput input, CancellationToken ct) =>
        (await executor.ExecuteAsync(envelope, Input(input) with { IdempotencyKey = envelope.BusinessKey }, ct)).Id;
}
