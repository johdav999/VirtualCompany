using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Agents;

namespace VirtualCompany.Infrastructure.Sales;

public sealed partial class MarketingAgentAnalysisService
{
    private async Task<RoleAgentAnalysisResult> AnalyzeSelectionAsync(Guid companyId, Guid agentId, Guid? actor,
        RoleAgentAnalysisRequest request, CancellationToken ct)
    {
        if (request.SubjectId is not Guid id || id == Guid.Empty || request.WorkspaceScope is not ("campaign" or "brief"))
            throw new ArgumentException("Choose a campaign or brief.", nameof(request.WorkspaceScope));
        var sources = new List<AgentAiSource>();
        var priorities = new List<RoleAgentPriority>();
        var missing = new List<string>();
        var campaignId = request.WorkspaceScope == "campaign" ? (Guid?)id : null;
        var briefs = db.MarketingContentBriefs.AsNoTracking().Where(x => x.CompanyId == companyId);
        if (request.WorkspaceScope == "brief")
        {
            var brief = await briefs.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new KeyNotFoundException();
            campaignId = brief.SalesCampaignId;
            briefs = briefs.Where(x => x.Id == id);
        }
        else briefs = briefs.Where(x => x.SalesCampaignId == id);
        if (campaignId.HasValue)
        {
            var campaign = await db.SalesCampaigns.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == campaignId, ct)
                ?? throw new KeyNotFoundException();
            sources.Add(new($"sales-campaign:{campaign.Id:N}", "sales_campaign", campaign.Name,
                $"Current campaign goal {campaign.Description}. Target {campaign.PrimaryObjectiveType} {campaign.PrimaryObjectiveTarget} {campaign.PrimaryObjectiveUnit} by {campaign.PrimaryObjectiveTargetUtc:O}. Budget {campaign.PlannedBudget} {campaign.BudgetCurrency}. Launch {campaign.ScheduledLaunchUtc:O}. State {campaign.LifecycleStatus}.", campaign.UpdatedUtc));
            if (campaign.PrimaryObjectiveTarget is null) missing.Add("Campaign objective target");
        }
        foreach (var item in await briefs.OrderByDescending(x => x.Status == "submitted").ThenBy(x => x.DueUtc).Take(20).ToListAsync(ct))
        {
            var source = $"marketing-content:{item.Id:N}";
            sources.Add(new(source, "marketing_content_brief", item.Title,
                $"Version {item.Version}; status {item.Status}; brief objective {item.MeasurableObjective}; purpose {Excerpt(item.Purpose)}; offer {Excerpt(item.Offer)}; CTA {item.CallToAction}; audience {Excerpt(item.Audience)}; due {item.DueUtc:O}.", item.UpdatedUtc));
            if (item.Status is "submitted" or "draft") priorities.Add(new("marketing_content", item.Id, item.Title,
                item.Status == "submitted" ? 80 : 40, item.Status, [item.Status], source));
        }
        var deliveries = db.MarketingChannelActions.AsNoTracking().Where(x => x.CompanyId == companyId);
        deliveries = request.WorkspaceScope == "brief" ? deliveries.Where(x => x.MarketingContentBriefId == id)
            : deliveries.Where(x => x.SalesCampaignId == id);
        foreach (var item in await deliveries.OrderByDescending(x => x.UpdatedUtc).Take(15).ToListAsync(ct))
            sources.Add(new($"marketing-channel-action:{item.Id:N}", "marketing_channel_action", item.ActionType,
                $"State {item.Status}; scheduled {item.ScheduledUtc:O}; approval linked {item.ApprovalRequestId.HasValue}; failure {item.FailureCode}.", item.UpdatedUtc));
        if (request.WorkspaceScope == "campaign")
        {
            if (await CampaignAcquisitionService.ReadFunnelAsync(db, companyId, id, ct) is { } funnel)
                sources.Add(new($"marketing-acquisition:{id:N}", "marketing_acquisition", funnel.CampaignName,
                    $"Campaign form inquiries {funnel.Inquiries}; qualified leads {funnel.QualifiedLeads}; Sales-accepted handoffs {funnel.AcceptedHandoffs}; confirmed booked demos {funnel.AcceptedDemos}. Counts describe recorded campaign inquiries and their Sales outcomes.", DateTime.UtcNow));
            var outcomes = await db.MarketingChannelObservations.AsNoTracking().Where(x => x.CompanyId == companyId &&
                x.SalesCampaignId == id && !x.IsSuperseded).OrderByDescending(x => x.PeriodEndUtc).Take(12).ToListAsync(ct);
            foreach (var x in outcomes)
                sources.Add(new($"marketing-observation:{x.Id:N}", "marketing_channel_observation", x.MetricCode,
                    $"Observed {x.Value} {x.Unit}; period {x.PeriodStartUtc:O} to {x.PeriodEndUtc:O}.", x.RetrievedUtc));
        }
        var capability = CapabilityId(request.AnalysisType);
        var result = await reasoning.ReasonAsync(new AgentReasoningRequest(companyId, agentId, capability, "1.0.0",
            "marketing-workspace-selection", "1.0.0",
            $"Advise the owner about this selected {request.WorkspaceScope}. Cite supplied sources for each material claim. Distinguish observed facts, inferences, and unknowns. Name the next internal review action and why it matters. Do not execute changes. {request.Objective}",
            sources, ["recommend"], [], actor), ct);
        var gaps = missing.Concat(result.MissingEvidence).Distinct().ToArray();
        return new(result.RunId, capability, result.Status, result.Summary, result.Confidence, DateTime.UtcNow, [],
            priorities, result.Claims, sources, gaps, result.NextActions, gaps.Length > 0 || result.Status != AgentAiRunStatuses.Completed, result.FailureCode);
    }

    // Keep decision-critical fields intact within the reasoning gateway's 5,000-character source limit.
    private static string Excerpt(string value) => value.Length <= 800 ? value : value[..799] + "…";
}
