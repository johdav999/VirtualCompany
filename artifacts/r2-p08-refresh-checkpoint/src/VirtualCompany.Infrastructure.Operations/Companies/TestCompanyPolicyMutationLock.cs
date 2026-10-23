using Microsoft.EntityFrameworkCore;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Companies;

internal static class TestCompanyPolicyMutationLock
{
    public static async Task AcquireAsync(VirtualCompanyDbContext db, Guid companyId, CancellationToken ct)
    {
        if (!db.Database.IsSqlServer()) return;
        var resource = $"test-company-policy:{companyId:D}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive',
                @LockOwner='Transaction', @LockTimeout=15000;
            IF @result < 0 THROW 51000, 'Test policy update is busy. Reload the policy and retry.', 1;
            """, ct);
    }
}
