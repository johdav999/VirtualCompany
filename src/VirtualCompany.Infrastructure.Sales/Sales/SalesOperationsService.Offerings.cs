using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Cockpit;
using VirtualCompany.Application.Products;
using VirtualCompany.Application.Sales;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Infrastructure.Sales;

public sealed partial class SalesOperationsService
{
    private readonly IProductCatalogQuery? _catalog;
    private readonly ITodayWorkspaceLensResolver? _lenses;

    private async Task<IReadOnlyList<SalesInquiry>> InquiriesAsync(Guid companyId, Guid leadId, Guid? inquiryId, CancellationToken ct)
    {
        var sources = await _dbContext.WebsiteLeadSubmissions.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.CompanyId == companyId && s.LeadId == leadId && (!inquiryId.HasValue || s.Id == inquiryId))
            .OrderByDescending(s => s.ReceivedUtc)
            .Select(s => new SalesInquiry(s.Id, s.SalesCampaignId,
                _dbContext.SalesCampaigns.IgnoreQueryFilters().Where(c => c.CompanyId == companyId && c.Id == s.SalesCampaignId)
                    .Select(c => c.Name).FirstOrDefault(), s.ReceivedUtc, s.MarketingVariantId, s.BriefVersion,
                s.OfferingRevisionId, null, null, null)).ToListAsync(ct);
        if (_catalog is null) return sources;
        foreach (var id in sources.Select(x => x.RevisionId).OfType<Guid>().Distinct().ToArray())
        {
            var offer = await _catalog.GetAsync(companyId, id, ct);
            if (offer is null) continue;
            for (var i = 0; i < sources.Count; i++)
                if (sources[i].RevisionId == id)
                    sources[i] = sources[i] with { Name = offer.Name, Revision = offer.Revision, ArtworkUrl = offer.ArtworkUrl };
        }
        return sources;
    }

    private static SalesValidationException TermsError() => Validation("Lines",
        System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv"
        ? "Kontrollera aktuella erbjudanden, pris, antal och valuta. Läs in affären igen om villkoren har ändrats."
        : "Review current offerings, price, quantity and currency. Reload the deal if terms have changed.");

    private async Task<Dictionary<Guid, OfferingRevisionDto>> ActiveOffersAsync(Guid companyId, CancellationToken ct)
    {
        if (_lenses is null || !(await _lenses.ResolveAsync(companyId, TodayWorkspaceLenses.Sales, ct))
            .AvailableLenses.Any(x => x.Lens == TodayWorkspaceLenses.Sales)) throw new UnauthorizedAccessException();
        if (_catalog is null) throw TermsError();
        return (await _catalog.ListAsync(companyId, ct, channel: "sales")).Where(x => x.IsAvailable).ToDictionary(x => x.RevisionId);
    }

    private async Task ApplyLinesAsync(Deal deal, IReadOnlyList<SalesLineInput> inputs, Guid userId, CancellationToken ct)
    {
        if (inputs is not { Count: > 0 and <= 100 } || deal.Status != SalesStatuses.Open) throw TermsError();
        var offers = await ActiveOffersAsync(deal.CompanyId, ct);
        var lines = new List<DealLine>();
        foreach (var input in inputs)
        {
            if (input is null || !offers.TryGetValue(input.RevisionId, out var offer) ||
                offer.Currency is not null && offer.Currency != deal.Currency ||
                input.Discount != 0 || input.Quantity <= 0 || input.UnitPrice is < 0 or >= 100000000000000m ||
                decimal.Round(input.UnitPrice, 4) != input.UnitPrice ||
                !(offer.PriceType switch
                {
                    "free" => input.UnitPrice == 0,
                    "fixed" => input.UnitPrice == offer.Amount,
                    "quote" => input.UnitPrice > 0,
                    _ => false
                })) throw TermsError();
            lines.Add(new DealLine(deal, offer.OfferingId, offer.RevisionId, offer.Revision,
                offer.Name, offer.ProductName, offer.Unit, input.Quantity, input.UnitPrice, input.Discount, offer.TaxBasis));
        }
        if (lines.Sum(x => x.Amount) >= 10000000000000000m ||
            lines.Where(x => x.TaxBasis != null).Select(x => x.TaxBasis).Distinct().Count() > 1) throw TermsError();
        deal.ReplaceLines(lines);
        _dbContext.Set<DealLine>().AddRange(lines);
        AddAudit(deal.CompanyId, userId, "sales.deal.lines", "deal", deal.Id, AuditEventOutcomes.Succeeded,
            "Sales deal terms confirmed.", new Dictionary<string, string?>
            {
                ["termsVersion"] = deal.TermsVersion.ToString(),
                ["revisions"] = string.Join(",", lines.Select(x => x.RevisionId)),
                ["currency"] = deal.Currency,
                ["amount"] = deal.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture)
            });
    }

    public async Task<SalesDealDetailResponse?> ReplaceLinesAsync(Guid companyId, Guid userId, Guid dealId, ReplaceSalesLines request, CancellationToken ct)
    {
        EnsureCompany(companyId);
        EnsureUser(userId);
        var deal = await _dbContext.Deals.IgnoreQueryFilters().Include(x => x.Lines)
            .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == dealId && !x.IsDeleted, ct);
        if (deal is null) return null;
        if (deal.TermsVersion != request.TermsVersion) throw TermsError();
        await ApplyLinesAsync(deal, request.Lines, userId, ct);
        try { await _dbContext.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw TermsError(); }
        return await GetDealAsync(companyId, dealId, ct);
    }
}
