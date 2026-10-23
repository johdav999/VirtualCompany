using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Sales;

public sealed partial class MarketingVideoService
{
    public async Task DeleteAsync(Guid companyId, Guid userId, Guid id, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
            var row = await db.Set<MarketingVideoProduction>().AsNoTracking()
                .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct)
                ?? throw new KeyNotFoundException("Video version is unavailable.");
            if (row.State == "deleted") { await tx.CommitAsync(ct); return; }
            if (row.State is not ("ready" or "failed" or "cancelled") || row.LeaseToken is not null)
                throw new InvalidOperationException("Cancel the render and wait for it to finish before deleting this version.");
            if (row.ApprovalRequestId is not null || row.ApprovalState == "approved")
                throw new InvalidOperationException("This version has an approval record and must be retained.");
            if (await db.Set<MarketingVideoPackage>().AnyAsync(x => x.CompanyId == companyId &&
                (x.PortraitFamilyId == row.FamilyId || x.SquareFamilyId == row.FamilyId || x.LandscapeFamilyId == row.FamilyId), ct))
                throw new InvalidOperationException("This version belongs to a three-format package. Use Remove package to hide the package.");
            await db.Set<MarketingVideoProduction>().Where(x => x.CompanyId == companyId && x.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "deleted").SetProperty(x => x.UpdatedUtc, DateTime.UtcNow), ct);
            await audit.WriteAsync(new(companyId, "user", userId, "marketing.video.deleted", "marketing_video", id.ToString(), "deleted",
                "Version removed from the content view; audit and stored media retained."), ct);
            await tx.CommitAsync(ct);
        });
    }
}
