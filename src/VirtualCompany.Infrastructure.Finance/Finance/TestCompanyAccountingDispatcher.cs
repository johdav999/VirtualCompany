using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
namespace VirtualCompany.Infrastructure.Finance;

public sealed class TestCompanyAccountingDispatcher(VirtualCompanyDbContext db, ITestCompanyExecutionBoundary execution,
    IFortnoxOutboundActionExecutor executor) : ITestCompanyAccountingDispatcher
{
    public async Task ProcessAsync(TestCompanyAccountingRequestedMessage message, CancellationToken ct)
    {
        var intent = await db.Set<TestCompanyAccountingExportIntent>().IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == message.CompanyId && x.ExportId == message.ExportId, ct)
            ?? throw TestCompanyAccountingPolicy.Denied("export_missing");
        if (message.Generation != intent.Generation) throw TestCompanyAccountingPolicy.Denied("stale_generation");
        using var worker = TestCompanyAccountingWorkerContext.Enter(message.CompanyId, intent.WriteRequestId);
        await execution.ExecuteAsync(new(message.CompanyId, intent.Generation, intent.ActorUserId, $"accounting-execution:{intent.ExportId:N}"),
            "workflow", token => executor.ExecuteApprovedAsync(message.CompanyId, intent.WriteRequestId, token), ct);
    }
}
