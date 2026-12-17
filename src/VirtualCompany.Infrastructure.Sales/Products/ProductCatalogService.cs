using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Cockpit;
using VirtualCompany.Application.Products;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Sales;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Infrastructure.Products;

internal static class CatalogAccess
{
    internal static bool Manage(ICompanyContextAccessor context, Guid companyId) =>
        context.CompanyId == companyId && context.Membership is { Status: CompanyMembershipStatus.Active,
            MembershipRole: CompanyMembershipRole.Owner or CompanyMembershipRole.Admin } member && member.CompanyId == companyId;

    internal static Guid RequireOwner(ICompanyContextAccessor context, Guid companyId) =>
        Manage(context, companyId) ? context.Membership!.UserId : throw new UnauthorizedAccessException("catalog_forbidden");
}

public sealed class ProductCatalogService(VirtualCompanyDbContext db, ICompanyContextAccessor context,
    ITodayWorkspaceLensResolver lenses) : IProductCatalogQuery
{
    private void Check(Guid companyId)
    {
        if (companyId == Guid.Empty || companyId != context.CompanyId)
            throw new UnauthorizedAccessException("catalog_forbidden");
    }

    private sealed record Entry(CatalogProduct Product, CatalogProductRevision Facts, CatalogOffering Offering, CatalogOfferingRevision Terms)
    {
        public OfferingRevisionDto Map(string? market = null, string? channel = null) =>
            new(Product.Id, Facts.Id, Offering.Id, Terms.Id, Terms.Revision, Product.Code, Facts.Name,
                Facts.ProductType, Facts.Description, Facts.Capabilities, Facts.Limitations, Facts.ArtworkUrl,
                Product.OwnerId, Offering.Code, Terms.Name, Terms.Summary, Terms.Conditions, Terms.Unit, Terms.PriceType,
                Terms.Amount, Terms.Currency, Terms.TaxBasis, Terms.Market, Terms.Channel, Utc(Terms.ValidFromUtc),
                Utc(Terms.ValidToUtc), Terms.Status, Terms.ApprovalId, Terms.Available(DateTime.UtcNow, market, channel), Product.SourceDocumentId);

        private static DateTime? Utc(DateTime? date) => date.HasValue ? DateTime.SpecifyKind(date.Value, DateTimeKind.Utc) : null;
    }

    private static IQueryable<Entry> Entries(VirtualCompanyDbContext db, Guid company, IQueryable<CatalogOfferingRevision> revisions) =>
        from r in revisions.AsNoTracking()
        join f in db.Set<CatalogProductRevision>().AsNoTracking() on r.ProductRevisionId equals f.Id
        join p in db.Set<CatalogProduct>().AsNoTracking() on r.ProductId equals p.Id
        join o in db.Set<CatalogOffering>().AsNoTracking() on r.OfferingId equals o.Id
        where r.CompanyId == company && f.CompanyId == company && p.CompanyId == company && o.CompanyId == company
        orderby p.Code, o.Code, r.Revision descending
        select new Entry(p, f, o, r);

    internal static async Task<OfferingRevisionDto> ReadAsync(VirtualCompanyDbContext db, Guid company, Guid id, CancellationToken ct) =>
        (await Entries(db, company, db.Set<CatalogOfferingRevision>().Where(x => x.Id == id)).SingleAsync(ct)).Map();

    // Public inquiry tokens resolve without a signed-in context. Every table is explicitly scoped in Entries.
    public static async Task<OfferingRevisionDto?> ResolveAsync(VirtualCompanyDbContext db, Guid companyId, Guid revisionId,
        CancellationToken ct, string? market = null, string? channel = null)
    {
        var row = await Entries(db, companyId, Published(db).Where(r => r.Id == revisionId)).IgnoreQueryFilters().SingleOrDefaultAsync(ct);
        return row?.Map(market, channel);
    }

    internal static IQueryable<CatalogOfferingRevision> Published(VirtualCompanyDbContext db) =>
        db.Set<CatalogOfferingRevision>().Where(x => x.Status == "approved" || x.Status == "superseded" || x.Status == "retired");

    public Task<OfferingRevisionDto?> GetAsync(Guid companyId, Guid revisionId, CancellationToken ct, string? market = null, string? channel = null)
    {
        Check(companyId);
        return ResolveAsync(db, companyId, revisionId, ct, market, channel);
    }

    public async Task<IReadOnlyList<OfferingRevisionDto>> ListAsync(Guid companyId, CancellationToken ct, string? market = null, string? channel = null)
    {
        Check(companyId);
        var rows = await Entries(db, companyId, db.Set<CatalogOfferingRevision>().Where(x => x.Status == "approved")).ToListAsync(ct);
        return rows.Select(r => r.Map(market, channel)).Where(x => x.IsAvailable).ToList();
    }

    public async Task<CatalogDto> WorkspaceAsync(Guid companyId, CancellationToken ct)
    {
        Check(companyId);
        var manage = CatalogAccess.Manage(context, companyId);
        var rows = await Entries(db, companyId, manage ? db.Set<CatalogOfferingRevision>().Where(x => x.Status != "discarded") : Published(db)).ToListAsync(ct);
        var offers = rows.Select(x => x.Map()).ToList();
        return new(manage, offers, await ReadLiveCampaignsAsync(companyId, offers, ct));
    }

    private async Task<IReadOnlyList<CatalogCampaignDto>> ReadLiveCampaignsAsync(Guid companyId,
        IReadOnlyList<OfferingRevisionDto> offers, CancellationToken ct)
    {
        var revisions = offers.Where(x => x.IsAvailable).Select(x => x.RevisionId).ToArray();
        if (revisions.Length == 0) return [];

        var scope = await lenses.ResolveAsync(companyId, TodayWorkspaceLenses.Marketing, ct);
        if (!scope.AvailableLenses.Any(x => x.Lens == TodayWorkspaceLenses.Marketing)) return [];

        return await (from campaign in CampaignAcquisitionService.LiveCampaigns(db, companyId).AsNoTracking()
                      join link in db.SalesCampaignOffers.AsNoTracking() on campaign.Id equals link.SalesCampaignId
                      where link.CompanyId == companyId && link.OfferingRevisionId.HasValue
                            && revisions.Contains(link.OfferingRevisionId.Value)
                      orderby campaign.Name, campaign.Id
                      select new CatalogCampaignDto(campaign.Id, link.OfferingRevisionId!.Value, campaign.Name))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<CatalogImportDto>> ImportsAsync(Guid companyId, CancellationToken ct)
    {
        CatalogAccess.RequireOwner(context, companyId);
        var docs = await db.CompanyKnowledgeDocuments.AsNoTracking().Where(x => x.CompanyId == companyId &&
            x.OriginalFileName == "product-catalog.md" && x.IngestionStatus == CompanyKnowledgeDocumentIngestionStatus.Processed).ToListAsync(ct);
        var codes = await db.Set<CatalogProduct>().Where(x => x.CompanyId == companyId).Select(x => x.Code).ToListAsync(ct);
        var result = new List<CatalogImportDto>();
        foreach (var doc in docs.Where(d => d.AccessScope.Visibility == "company" && d.AccessScope.CompanyId == companyId))
        {
            void Add(Guid key, string title, string preview)
            {
                var code = $"P-{key:N}".ToUpperInvariant();
                result.Add(new(doc.Id, title, preview[..Math.Min(4000, preview.Length)], code, codes.Contains(code)));
            }
            if (doc.Metadata.GetValueOrDefault("onboardingEntries") is JsonObject { Count: > 0 } entries)
            {
                foreach (var (key, node) in entries)
                {
                    if (!Guid.TryParse(key, out var identity) || node is not JsonObject item || item["sources"] is not JsonObject sources) continue;
                    var values = sources.SelectMany(s => (s.Value as JsonObject)?["values"] as JsonArray ?? new JsonArray());
                    Add(identity, item["name"]?.ToString() ?? doc.Title, string.Join("\n", values.Select(v => v?.ToString())));
                }
            }
            else if (doc.SourceRef?.StartsWith("guided-onboarding:", StringComparison.Ordinal) == true && doc.ExtractedText is { Length: > 0 } text)
                Add(doc.Id, doc.Title, text);
        }
        return result;
    }
}
