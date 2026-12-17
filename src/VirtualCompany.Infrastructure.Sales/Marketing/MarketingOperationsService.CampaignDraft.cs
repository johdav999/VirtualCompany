using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;
using static VirtualCompany.Infrastructure.Sales.MarketingDraftContext;

namespace VirtualCompany.Infrastructure.Sales;

public sealed partial class MarketingOperationsService
{
    public async Task<PrepareMarketingCampaignPortfolioRequest> SuggestCampaignDraftAsync(Guid companyId, Guid planId,
        MarketingCampaignDraftInputs inputs, string? actionKey, DateTime today, CancellationToken ct)
    {
        var plan = await GetPlanPortfolioAsync(companyId, planId, ct) ?? throw Missing("choose_plan");
        var objectiveLink = plan.Objectives.FirstOrDefault(x => x.Status == MarketingStatuses.Active &&
            plan.Campaigns.All(c => c.ObjectiveId != x.Id)) ?? plan.Objectives.FirstOrDefault(x => x.Status == MarketingStatuses.Active)
            ?? throw Missing("choose_objective");
        var objective = await _db.MarketingObjectives.AsNoTracking().IgnoreQueryFilters()
            .SingleAsync(x => x.CompanyId == companyId && x.Id == objectiveLink.Id, ct);
        var company = await _db.Companies.AsNoTracking().SingleAsync(x => x.Id == companyId, ct);
        if (string.IsNullOrWhiteSpace(company.Language) || string.IsNullOrWhiteSpace(company.Timezone)) throw Missing("set_language_zone");
        var audiences = plan.Segments.Where(x => x.Status is MarketingStrategicStatuses.Approved or MarketingStrategicStatuses.Active).ToArray();
        if (audiences.Length == 0) throw Missing("approve_audience");
        var start = new[] { today, plan.Summary.StartsUtc, objective.PeriodStartUtc }.Max();
        var end = new[] { plan.Summary.EndsUtc, objective.PeriodEndUtc }.Min();
        if (end <= start) throw Missing("align_dates");

        var segmentIds = audiences.Select(x => x.SegmentVersionId).ToArray();
        var eligibleCampaigns = plan.Campaigns.Where(c => c.ObjectiveId == objective.Id && c.SegmentVersionIds.Order().SequenceEqual(segmentIds.Order()))
            .Select(c => c.CampaignId).ToArray();
        var previous = await _db.MarketingContentBriefs.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.MarketingPlanId == planId && x.SalesCampaignId.HasValue &&
                eligibleCampaigns.Contains(x.SalesCampaignId.Value) && x.Status == MarketingStatuses.Approved)
            .OrderByDescending(x => x.UpdatedUtc).ThenBy(x => x.Id).FirstOrDefaultAsync(ct);
        var offer = string.IsNullOrWhiteSpace(inputs.Offer) ? previous?.Offer : inputs.Offer.Trim();
        var cta = string.IsNullOrWhiteSpace(inputs.CallToAction) ? previous?.CallToAction : inputs.CallToAction.Trim();
        var channel = string.IsNullOrWhiteSpace(inputs.Channel) ? previous?.Channel : inputs.Channel.Trim();
        if (string.IsNullOrWhiteSpace(offer) || offer == "Not specified" || string.IsNullOrWhiteSpace(channel) ||
            string.IsNullOrWhiteSpace(cta) || cta is "Review campaign" or "Review and approve the next step")
            throw Missing("review_brief");
        if (offer.Length > 200 || cta.Length > 500 || channel.Length > 40) throw Missing("review_brief");
        var launch = start.AddTicks((end - start).Ticks / 3);
        var review = launch.AddTicks((end - launch).Ticks / 2);
        var item = new MarketingCampaignPortfolioItemRequest($"{plan.Summary.Name} · {objective.Name}", objective.Name,
            objective.Id, objective.Name, segmentIds, plan.Summary.RemainingBudget, plan.Summary.BudgetCurrency, plan.Campaigns.Count + 1,
            CampaignTypes.LeadGeneration, "marketing_segment", objective.TargetValue, objective.Unit, end, start, launch, review, end,
            company.Timezone, company.Language, [channel], offer, [objective.Name], [offer], string.Join(", ", audiences.Select(x => x.SegmentName)),
            objective.Name, plan.EvidenceReferences, plan.MissingEvidence, CallToAction: cta);
        return new(planId, plan.Summary.Version, [item], actionKey ?? $"maya-plan-portfolio:{planId:N}:v{plan.Summary.Version}", inputs.AgentId);
    }
}
