using Microsoft.EntityFrameworkCore;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Products;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Infrastructure.Sales;

internal sealed record CampaignCatalog(Guid? RevisionId, OfferingRevisionDto? Offer)
{
    internal bool Available => RevisionId is null || Offer is { IsAvailable: true };

    internal static async Task<CampaignCatalog> ForDeliveryAsync(VirtualCompanyDbContext db,
        VirtualCompany.Domain.Entities.MarketingChannelAction action, CancellationToken ct)
    {
        var briefCampaign = action.MarketingContentBriefId is Guid briefId
            ? await db.MarketingContentBriefs.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == action.CompanyId && x.Id == briefId)
                .Select(x => x.SalesCampaignId).SingleOrDefaultAsync(ct)
            : null;
        if (briefCampaign.HasValue && action.SalesCampaignId.HasValue && action.SalesCampaignId != briefCampaign)
            return new(Guid.Empty, null);
        return await ReadAsync(db, action.CompanyId, briefCampaign ?? action.SalesCampaignId, ct, "social");
    }

    internal static async Task<CampaignCatalog> ReadAsync(VirtualCompanyDbContext db, Guid companyId,
        Guid? campaignId, CancellationToken ct, string? channel = null)
    {
        if (!campaignId.HasValue) return new(null, null);
        var revision = await db.SalesCampaignOffers.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.SalesCampaignId == campaignId && x.OfferingRevisionId.HasValue)
            .Select(x => x.OfferingRevisionId).SingleOrDefaultAsync(ct);
        return new(revision, revision is Guid id
            ? await ProductCatalogService.ResolveAsync(db, companyId, id, ct, channel: channel)
            : null);
    }
}
