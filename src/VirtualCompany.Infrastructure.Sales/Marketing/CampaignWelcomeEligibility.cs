using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Sales;

internal static class CampaignWelcomeEligibility
{
    internal static async Task<bool> IsSuppressedAsync(VirtualCompanyDbContext db, Guid companyId, Contact contact, CancellationToken ct,
        string? submittedCompany = null, Guid? executionId = null)
    {
        var id = contact.Id.ToString("D");
        var email = contact.Email.ToLowerInvariant();
        var domain = email.Split('@').Last();
        var name = contact.FullName.ToLowerInvariant();
        var now = DateTime.UtcNow;
        var companyName = submittedCompany?.Trim().ToLowerInvariant();
        return await db.SalesSuppressions.IgnoreQueryFilters().AnyAsync(s => s.CompanyId == companyId && s.IsActive &&
            (s.ExpiresUtc == null || s.ExpiresUtc > now) && ((s.ScopeType == "email" && s.ScopeValue == email) ||
            (s.ScopeType == "contact" && s.ScopeValue == id) || (s.ScopeType == "domain" && s.ScopeValue == domain) ||
            (s.ScopeType == "person" && s.ScopeValue == name) ||
            (s.ScopeType == "company" && (s.ScopeValue == companyName || db.CustomerCompanies.IgnoreQueryFilters().Any(c =>
                c.CompanyId == companyId && c.Id == contact.CustomerCompanyId && c.Name.ToLower() == s.ScopeValue) ||
                executionId.HasValue && db.WebsiteLeadSubmissions.IgnoreQueryFilters().Any(f => f.CompanyId == companyId &&
                    f.ContactId == contact.Id && f.SequenceExecutionId == executionId && f.CompanyName != null && f.CompanyName.ToLower() == s.ScopeValue)))), ct);
    }

    internal static async Task<bool> CanDeliverAsync(VirtualCompanyDbContext db, SalesSequenceExecutionStep step, CancellationToken ct)
    {
        var campaign = step.SequenceExecution.SalesCampaign;
        var contact = step.SequenceExecution.Contact;
        var catalog = await CampaignCatalog.ReadAsync(db, step.CompanyId, campaign.Id, ct, "website");
        if (!catalog.Available) return false;
        if (catalog.RevisionId is Guid revision)
        {
            var source = await db.WebsiteLeadSubmissions.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == step.CompanyId && x.SalesCampaignId == campaign.Id &&
                    x.SequenceExecutionId == step.SequenceExecutionId && x.ContactId == contact.Id &&
                    x.OfferingRevisionId == revision && x.MarketingVariantId.HasValue && x.BriefVersion.HasValue)
                .Select(x => new { x.MarketingVariantId, x.BriefVersion, x.OfferApprovalId })
                .FirstOrDefaultAsync(ct);
            if (source is null || !await CampaignAcquisitionService.IsAvailableAsync(db,
                    new(step.CompanyId, campaign.Id, source.MarketingVariantId!.Value, source.BriefVersion!.Value,
                        source.OfferApprovalId, revision), ct)) return false;
        }
        return !contact.IsDeleted && contact.Status == SalesStatuses.Active && campaign.OutboundEnabled &&
            await CampaignAcquisitionService.LiveCampaigns(db,step.CompanyId).AnyAsync(c => c.Id == campaign.Id,ct) &&
            await db.SalesContactPermissions.IgnoreQueryFilters().AnyAsync(p => p.CompanyId == step.CompanyId && p.ContactId == contact.Id &&
                p.Channel == "email" && p.Address == contact.Email && p.Status == "granted", ct) &&
            !await IsSuppressedAsync(db, step.CompanyId, contact, ct, executionId:step.SequenceExecutionId);
    }
}
