using Microsoft.EntityFrameworkCore;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Companies;

internal static class TestCompanyProvisioningLock
{
    // Serialize creation for one actor, including their company-selection preference and eligibility.
    // SQL Server's transaction-owned lock is released on both rollback and commit.
    public static async Task AcquireAsync(VirtualCompanyDbContext db, Guid userId, CancellationToken ct)
    {
        if (!db.Database.IsSqlServer()) return; // SQLite is used only for deterministic test coverage.
        var resource = $"test-company-provision:{userId:D}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive',
                @LockOwner='Transaction', @LockTimeout=15000;
            IF @result < 0 THROW 51000, 'Test company provisioning is busy. Retry the same request.', 1;
            """, ct);
    }
}
