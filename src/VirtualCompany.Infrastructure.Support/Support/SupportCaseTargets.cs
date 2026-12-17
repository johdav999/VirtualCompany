using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Support;

internal static class SupportCaseTargets
{
    internal static async Task<string?> GetTierAsync(VirtualCompanyDbContext db, SupportCase item, CancellationToken ct)
    {
        if (item.CustomerCompanyId is not Guid customerId) return null;
        return await db.CustomerCompanies.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == item.CompanyId && x.Id == customerId && !x.IsDeleted)
            .Select(x => x.SupportTier).SingleOrDefaultAsync(ct);
    }

    internal static async Task ApplyAsync(ISupportSlaPolicyService policies, SupportCase item, string? tier, CancellationToken ct)
    {
        var policy = await policies.ResolveAsync(item.CompanyId, item.Category, item.Priority, tier, item.CreatedUtc, ct);
        item.SetSla(item.FirstResponseSentUtc.HasValue ? item.FirstResponseDueUtc ?? policy.FirstResponseDueUtc : policy.FirstResponseDueUtc,
            policy.ResolutionDueUtc);
        if (item.PendingResponseSinceUtc is DateTime start)
        {
            var next = await policies.ResolveAsync(item.CompanyId, item.Category, item.Priority, tier, start, ct);
            item.SetNextResponse(start, next.NextResponseDueUtc ?? next.FirstResponseDueUtc);
        }
    }
}
