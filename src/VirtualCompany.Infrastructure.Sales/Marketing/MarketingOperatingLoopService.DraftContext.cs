using static VirtualCompany.Infrastructure.Sales.MarketingDraftContext;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Sales;

public sealed partial class MarketingOperatingLoopService
{
    private async Task<(DateTime Start, DateTime End, string Currency, Guid? ObjectiveId)> ResolvePlanningWindowAsync(
        Guid companyId, Guid? affectedId, MarketingAssignmentContextDto? assignment, DateTime today, CancellationToken ct)
    {
        var currency = await db.Companies.AsNoTracking().Where(x => x.Id == companyId).Select(x => x.Currency).SingleAsync(ct);
        if (string.IsNullOrWhiteSpace(currency)) throw Missing("set_currency");
        var objectives = db.MarketingObjectives.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && x.Status == MarketingStatuses.Active && x.PeriodEndUtc > today);
        var objective = affectedId.HasValue ? await objectives.FirstOrDefaultAsync(x => x.Id == affectedId, ct) : null;
        if (assignment == null && objective == null)
            objective = await objectives.OrderBy(x => x.PeriodEndUtc).ThenBy(x => x.Id).FirstOrDefaultAsync(ct) ?? throw Missing("choose_objective");
        var start = new[] { today, assignment?.StartUtc ?? today, objective?.PeriodStartUtc ?? today }.Max();
        var end = new[] { assignment?.TargetUtc ?? DateTime.MaxValue, objective?.PeriodEndUtc ?? DateTime.MaxValue }.Min();
        if (end <= start) throw Missing("align_dates");
        return (start, end, currency, objective?.Id);
    }

    private async Task<CreateMarketingContentBriefRequest> ResolveCampaignBriefAsync(
        Guid companyId, Guid? campaignId, string title, string sourceVersion, CancellationToken ct)
    {
        var query = db.SalesCampaigns.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId);
        if (campaignId.HasValue) query = query.Where(x => x.Id == campaignId);
        else query = query.Where(x => x.LifecycleStatus == CampaignLifecycleStatuses.Draft || x.LifecycleStatus == CampaignLifecycleStatuses.Planning);
        var candidates = await query.Take(2).ToListAsync(ct);
        if (candidates.Count != 1) throw Missing("choose_campaign");
        var campaign = candidates[0];
        var approved = await db.MarketingContentBriefs.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.SalesCampaignId == campaign.Id && x.Status == MarketingStatuses.Approved)
            .OrderByDescending(x => x.UpdatedUtc).ThenBy(x => x.Id).FirstOrDefaultAsync(ct) ?? throw Missing("review_brief");
        if (approved.MarketingCustomerSegmentVersionId == null ||
            !await db.MarketingCustomerSegmentVersions.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId &&
                x.Id == approved.MarketingCustomerSegmentVersionId && (x.Status == MarketingStrategicStatuses.Approved || x.Status == MarketingStrategicStatuses.Active), ct))
            throw Missing("approve_audience");
        if (string.IsNullOrWhiteSpace(approved.CallToAction) || approved.CallToAction is "Review campaign" or "Review and approve the next step" or "Not specified") throw Missing("review_brief");
        var offer = approved.Offer;
        if (string.IsNullOrWhiteSpace(offer) || offer == "Not specified")
            offer = await db.SalesCampaignOffers.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && x.SalesCampaignId == campaign.Id && !x.NoOfferRequired)
                .OrderByDescending(x => x.CreatedUtc).ThenBy(x => x.Id).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? throw Missing("review_brief");
        return new(campaign.Id, approved.MarketingPlanId, title, approved.Purpose, approved.Audience, approved.Channel,
            campaign.CommunicationLanguage ?? approved.Language, approved.Tone, approved.CallToAction,
            campaign.ScheduledLaunchUtc ?? approved.DueUtc ?? campaign.EndsUtc, approved.MarketingCustomerSegmentVersionId,
            approved.MeasurableObjective, approved.FunnelStage, approved.CustomerInsight, approved.KeyMessage, approved.SupportingPointsJson, offer,
            approved.RequiredClaimsJson, approved.ProhibitedClaimsJson, approved.SeoRequirementsJson, approved.VisualDirection,
            approved.DesiredFormatsJson, approved.VariantRequirementsJson,
            JsonSerializer.Serialize(new { sourceVersion, briefId = approved.Id, briefVersion = approved.Version, sourceEvidence = approved.EvidenceRequirementsJson }),
            approved.ApprovalPolicyJson);
    }
}
