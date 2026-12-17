using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Sales;

public sealed partial class CampaignPlanningService
{
    public async Task<MarketingCampaignGoalEdit?> GetGoalAsync(Guid companyId, Guid campaignId, CancellationToken ct)
    {
        var c = await _db.SalesCampaigns.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == campaignId, ct);
        if (c == null) return null;
        var currency = c.BudgetCurrency ?? await _db.Companies.Where(x => x.Id == companyId).Select(x => x.Currency).SingleAsync(ct);
        var validZone = TimeZoneInfo.TryFindSystemTimeZoneById(c.TimeZoneId, out var zone);
        var date = c.PrimaryObjectiveTargetUtc ?? c.EndsUtc;
        return new(c.ConcurrencyVersion, c.Description, c.PrimaryObjectiveType, c.PrimaryObjectiveUnit, c.PrimaryObjectiveTarget,
            date.HasValue && validZone ? LocalDate(date.Value, zone!) : null, c.PlannedBudget, currency,
            validZone && c.LifecycleStatus is CampaignLifecycleStatuses.Draft or CampaignLifecycleStatuses.Planning);
    }

    private static DateOnly LocalDate(DateTime utc, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone));

    public async Task<bool> ConfigureInitiativeAsync(Guid companyId, Guid userId, Guid campaignId, MarketingCampaignGoalEdit input, CancellationToken ct)
    {
        var c = await InitiativeQuery(companyId, tracking: true).SingleOrDefaultAsync(x => x.Id == campaignId, ct);
        if (c == null) return false;
        if (c.ConcurrencyVersion != input.Version) throw new DbUpdateConcurrencyException();
        if (c.LifecycleStatus is not (CampaignLifecycleStatuses.Draft or CampaignLifecycleStatuses.Planning))
            throw new MarketingCampaignInputException("CampaignGoalLocked");
        if (string.IsNullOrWhiteSpace(input.Goal) || input.Goal.Trim().Length > 1000 || input.Target is null or <= 0 or > 1000000000 ||
            input.Budget is < 0 or > 999999999999m || input.TargetOn is null || string.IsNullOrWhiteSpace(input.Metric) ||
            (input.Metric != c.PrimaryObjectiveType && input.Metric is not ("inquiry" or "qualified_lead" or "sales_accepted_demo")))
            throw new MarketingCampaignInputException("CampaignInvalidInput");
        var unit = input.Metric == c.PrimaryObjectiveType ? c.PrimaryObjectiveUnit ?? "count" : "count";
        if (unit == "count" && decimal.Truncate(input.Target.Value) != input.Target.Value) throw new MarketingCampaignInputException("CampaignInvalidInput");
        var currency = input.Currency?.Trim().ToUpperInvariant();
        if (input.Budget.HasValue && (currency is not { Length: 3 } || !currency.All(char.IsAsciiLetter)) ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(c.TimeZoneId, out var zone)) throw new MarketingCampaignInputException("CampaignInvalidLocale");
        var allocation = await _db.MarketingPlanCampaigns.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.SalesCampaignId == campaignId, ct);
        if (allocation != null && input.Budget.HasValue && (allocation.BudgetCurrency != currency ||
            !allocation.AllocatedBudget.HasValue || input.Budget > allocation.AllocatedBudget))
            throw new MarketingCampaignInputException("CampaignAllocationExceeded");
        var local = input.TargetOn.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local)) throw new MarketingCampaignInputException("CampaignInvalidDates");
        var target = c.PrimaryObjectiveTargetUtc is DateTime original && LocalDate(original, zone) == input.TargetOn
            ? DateTime.SpecifyKind(original, DateTimeKind.Utc) : TimeZoneInfo.ConvertTimeToUtc(local, zone);
        if (target < c.ScheduledLaunchUtc) throw new MarketingCampaignInputException("CampaignInvalidDates");
        c.ChangePlanningGoal(input.Goal, input.Metric, input.Target.Value, unit, target, input.Budget, currency);
        var primary = c.Objectives.Where(x => x.IsPrimary).ToArray();
        if (primary.Length == 0)
            _db.SalesCampaignObjectives.Add(new(Guid.NewGuid(), companyId, campaignId, input.Metric, input.Target.Value, unit, target, true));
        else
            foreach (var objective in primary) objective.Revise(input.Metric, input.Target.Value, unit, target);
        var kpis = await _db.SalesCampaignKpiDefinitions.IgnoreQueryFilters().Where(x => x.CompanyId == companyId &&
            x.SalesCampaignId == campaignId && x.Key == "primary_objective").OrderByDescending(x => x.Version).ToArrayAsync(ct);
        kpis.FirstOrDefault()?.RevisePrimaryObjective(input.Metric, unit, input.Target.Value);
        Audit(companyId, userId, "sales.campaign.goal_updated", campaignId, "Updated the campaign objective and planned budget.");
        await _db.SaveChangesAsync(ct);
        return true;
    }
}
