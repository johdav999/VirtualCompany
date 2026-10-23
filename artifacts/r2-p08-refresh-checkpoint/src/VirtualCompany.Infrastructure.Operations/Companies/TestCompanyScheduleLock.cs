using Microsoft.EntityFrameworkCore;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Companies;

internal static class TestCompanyScheduleLock
{
    public static async Task AcquireAsync(VirtualCompanyDbContext db, Guid companyId, CancellationToken ct)
    {
        if (!db.Database.IsSqlServer()) return;
        // Always generation first: reservation cannot commit across P01's fence.
        foreach (var resource in new[] { $"test-company-generation:{companyId:D}", $"test-company-schedules:{companyId:D}" })
            await db.Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000; IF @r < 0 THROW 51000, 'Test activity is busy. Retry the original command.', 1;", ct);
    }
}
