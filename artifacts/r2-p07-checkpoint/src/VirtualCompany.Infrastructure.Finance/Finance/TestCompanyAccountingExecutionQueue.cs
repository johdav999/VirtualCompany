using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
namespace VirtualCompany.Infrastructure.Finance;

// The ordinary approval callback and all public executor entry points use this queue.
public sealed class TestCompanyAccountingExecutionQueue(VirtualCompanyDbContext db, TestCompanyAccountingPolicy policy,
    ITestCompanyExecutionBoundary execution, ICompanyOutboxEnqueuer outbox) : ITestCompanyAccountingExecutionQueue
{
    public async Task<bool> TryQueueAsync(Guid companyId, Guid writeRequestId, CancellationToken ct)
    {
        if (!await db.Companies.AsNoTracking().AnyAsync(x => x.Id == companyId && x.IsTestCompany, ct)) return false;
        var intent = await db.Set<TestCompanyAccountingExportIntent>().IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.WriteRequestId == writeRequestId, ct)
            ?? throw TestCompanyAccountingPolicy.Denied("export_missing");
        var parent = TestCompanyExecutionContext.Current;
        if (parent is not null && (parent.CompanyId != companyId || parent.Generation != intent.Generation))
            throw TestCompanyAccountingPolicy.Denied("stale_generation");
        // Approval callbacks run inside their existing transaction. Enqueue atomically
        // there; the protected Save rechecks generation under the same SQL lock.
        using var ambient = TestCompanyExecutionContext.Enter(new(companyId, intent.Generation, intent.ActorUserId,
            $"accounting-queue:{intent.ExportId:N}"), TestCompanyExecutionContext.Lease);
        await execution.CheckAsync(companyId, intent.Generation, ct);
        var token = ct;
        {
            var command = await db.FinanceIntegrationWriteCommands.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(x => x.CompanyId == companyId && x.Id == writeRequestId, token);
            if (command.Status == FinanceIntegrationWriteCommandRecordStatuses.Executed) return true;
            await policy.CheckRouteAsync(new(companyId, intent.ConnectionId, ApprovedApprovalId: command.ApprovalId, WriteRequestId: writeRequestId),
                "POST", "vouchers", TestCompanyAccountingPolicy.Endpoint, token);
            outbox.Enqueue(companyId, TestCompanyAccountingRequestedMessage.Topic, new TestCompanyAccountingRequestedMessage(companyId, intent.ExportId, intent.Generation),
                idempotencyKey: $"test-accounting:{intent.Generation}:{intent.ExportId:N}");
            await db.SaveChangesAsync(token);
        }
        return true;
    }
}

internal static class TestCompanyAccountingWorkerContext
{
    private static readonly AsyncLocal<(Guid Company, Guid Write)?> Current = new();
    public static bool IsDispatching(Guid company, Guid write) => Current.Value == (company, write);
    public static IDisposable Enter(Guid company, Guid write)
    { var previous = Current.Value; Current.Value = (company, write); return new Restore(previous); }
    private sealed class Restore((Guid Company, Guid Write)? previous) : IDisposable
    { public void Dispose() => Current.Value = previous; }
}
