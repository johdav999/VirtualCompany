using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Sales;

internal static class MarketingPlanningCalendar
{
    internal sealed record Plan(Guid Id, string Name, DateTime StartsUtc, DateTime EndsUtc, string Status);
    internal sealed record Brief(Guid Id, string Title, DateTime? DueUtc, string Status, Guid? CampaignId, Guid? PlanId);

    internal static async Task<(int CampaignCount, IReadOnlyList<MarketingCalendarItemDto> Items)> ReadAsync(
        VirtualCompanyDbContext db, Guid companyId, DateTime fromUtc, DateTime toUtc, CancellationToken ct,
        IEnumerable<Plan>? plans = null, IEnumerable<Brief>? content = null, Guid? campaignId = null)
    {
        plans ??= await db.MarketingPlans.AsNoTracking().Where(p => p.CompanyId == companyId && p.EndsUtc >= fromUtc && p.StartsUtc < toUtc &&
                (!campaignId.HasValue || db.MarketingPlanCampaigns.Any(l => l.CompanyId == companyId && l.SalesCampaignId == campaignId && l.MarketingPlanId == p.Id)))
            .Select(p => new Plan(p.Id, p.Name, p.StartsUtc, p.EndsUtc, p.Status)).ToListAsync(ct);
        content ??= await db.MarketingContentBriefs.AsNoTracking().Where(b => b.CompanyId == companyId && b.DueUtc >= fromUtc && b.DueUtc < toUtc &&
                (!campaignId.HasValue || b.SalesCampaignId == campaignId))
            .Select(b => new Brief(b.Id, b.Title, b.DueUtc, b.Status, b.SalesCampaignId, b.MarketingPlanId)).ToListAsync(ct);
        var campaigns = await db.SalesCampaigns.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.CreatedUtc < toUtc && (!campaignId.HasValue || x.Id == campaignId))
            .Select(x => new { x.Id, x.Name, x.Status, x.CreatedUtc, x.PlanningStartsUtc, x.ScheduledLaunchUtc, x.ReviewDueUtc, x.EndsUtc, x.OwnerAgentId })
            .ToListAsync(ct);
        var planSpans = plans.Where(x => x.EndsUtc >= fromUtc && x.StartsUtc < toUtc)
            .Select(x => new MarketingCalendarItemDto(x.Id, "plan_span", x.Name, x.StartsUtc, x.EndsUtc,
                x.Status, null, null, true, "marketing_plan", x.Id, x.Id, "none", $"/marketing?section=Plans&planId={x.Id:D}"));
        var activities = await db.SalesCampaignActivities.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.DueUtc >= fromUtc && x.PlannedStartUtc < toUtc && (!campaignId.HasValue || x.SalesCampaignId == campaignId))
            .Select(x => new MarketingCalendarItemDto(x.Id, "activity", x.Name, x.PlannedStartUtc, x.DueUtc,
                x.Status, x.SalesCampaignId, x.OwnerAgentId, true, "campaign_activity", x.Id, null, "none", $"/sales/campaigns/{x.SalesCampaignId:D}"))
            .ToListAsync(ct);
        var campaignLinks = await db.MarketingPlanCampaigns.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && (!campaignId.HasValue || x.SalesCampaignId == campaignId))
            .ToDictionaryAsync(x => x.SalesCampaignId, x => x.MarketingPlanId, ct);
        var campaignMilestones = campaigns.SelectMany(x => new[]
            {
                (Kind: "campaign_planning", Date: x.PlanningStartsUtc ?? x.CreatedUtc),
                (Kind: "campaign_launch", Date: x.ScheduledLaunchUtc ?? DateTime.MinValue),
                (Kind: "campaign_review", Date: x.ReviewDueUtc ?? DateTime.MinValue),
                (Kind: "campaign_end", Date: x.EndsUtc ?? DateTime.MinValue)
            }.Where(m => m.Date >= fromUtc && m.Date < toUtc)
            .Select(m => new MarketingCalendarItemDto(StableCalendarItemId(x.Id, m.Kind), m.Kind, x.Name, m.Date, m.Date, x.Status, x.Id, x.OwnerAgentId,
                false, "sales_campaign", x.Id, campaignLinks.GetValueOrDefault(x.Id), "none", $"/sales/campaigns/{x.Id:D}")));
        var contentMilestones = content.Where(x => x.DueUtc >= fromUtc && x.DueUtc < toUtc).Select(x =>
            new MarketingCalendarItemDto(x.Id, "content_due", x.Title, x.DueUtc!.Value, x.DueUtc.Value, x.Status, x.CampaignId, null,
                false, "marketing_content_brief", x.Id, x.PlanId, x.Status == MarketingStatuses.Draft ? "attention" : "none", $"/marketing?section=Content&briefId={x.Id:D}"));
        var calendar = campaigns
            .Where(x => x.ScheduledLaunchUtc.HasValue && x.ScheduledLaunchUtc >= fromUtc && x.ScheduledLaunchUtc < toUtc)
            .Select(x => new MarketingCalendarItemDto(x.Id, "campaign_launch", x.Name, x.ScheduledLaunchUtc!.Value,
                x.ScheduledLaunchUtc.Value, x.Status, x.Id, x.OwnerAgentId, false, "sales_campaign", x.Id,
                campaignLinks.GetValueOrDefault(x.Id), "none", $"/sales/campaigns/{x.Id:D}"))
            .Concat(activities)
            .Concat(planSpans)
            .Concat(campaignMilestones.Where(x => x.Kind != "campaign_launch"))
            .Concat(contentMilestones)
            .OrderBy(x => x.StartsUtc)
            .ToArray();

        return (campaigns.Count, calendar);
    }
    private static Guid StableCalendarItemId(Guid sourceId, string kind)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"marketing-calendar:{sourceId:D}:{kind}"));
        return new Guid(hash.AsSpan(0, 16));
    }

}
