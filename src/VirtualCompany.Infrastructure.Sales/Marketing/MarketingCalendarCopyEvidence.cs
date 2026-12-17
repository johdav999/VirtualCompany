using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Sales;

internal static class MarketingCalendarCopyEvidence
{
    internal static async Task<bool> IsCurrentAsync(VirtualCompanyDbContext db, MarketingChannelAction action, CancellationToken ct)
    {
        JsonDocument parsed;
        try { parsed = JsonDocument.Parse(action.PayloadJson); }
        catch (JsonException) { return false; }
        using var payload = parsed;
        if (payload.RootElement.ValueKind != JsonValueKind.Object || !payload.RootElement.TryGetProperty("calendarVariantId", out var variant)) return true;
        if (variant.ValueKind != JsonValueKind.String || !variant.TryGetGuid(out var id) ||
            !payload.RootElement.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String) return false;
        var current = await db.MarketingContentVariants.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == action.CompanyId && x.Id == id && x.MarketingContentBriefId == action.MarketingContentBriefId &&
                x.Status == MarketingStatuses.Approved).Select(x => x.Body).SingleOrDefaultAsync(ct);
        return current != null && string.Equals(current, text.GetString(), StringComparison.Ordinal);
    }
}
