using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Finance;

internal sealed record XeroReceivableObservation(decimal Total, decimal Open, DateTime ObservedUtc)
{
    internal static async Task<Dictionary<Guid, XeroReceivableObservation>> ReadAsync(VirtualCompanyDbContext db,
        Guid companyId, Guid[] invoiceIds, DateTime cutoffExclusive, CancellationToken ct)
    {
        if (invoiceIds.Length == 0) return [];
        var rows = await db.FinanceIntegrationAuditEvents.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.ProviderKey == FinanceIntegrationProviderKeys.Xero &&
                x.EventType == XeroSyncService.Observation && x.CreatedUtc < cutoffExclusive &&
                x.InternalRecordId.HasValue && invoiceIds.Contains(x.InternalRecordId.Value))
            .GroupBy(x => x.InternalRecordId).Select(g => g.OrderByDescending(x => x.CreatedUtc).First()).ToListAsync(ct);
        return rows.Where(x => x.Metadata["total"] != null && x.Metadata["open"] != null)
            .ToDictionary(x => x.InternalRecordId!.Value, x => new XeroReceivableObservation(
                x.Metadata["total"]!.GetValue<decimal>(), x.Metadata["open"]!.GetValue<decimal>(), x.CreatedUtc));
    }
}
