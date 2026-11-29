using System.Globalization;
using System.Text.Json;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

public sealed class FinanceLiquidityReportMonitor(
    IFinanceAutonomyGrantService grants, IFinanceAutonomyPolicyEvaluator policy,
    IFinanceAutonomyTriggerService triggers, IFinanceAgentInsightRepository insights,
    IAuditEventWriter audit, TimeProvider clock) : IReportCompletionHandler, IReportMonitorGrantReader
{
    public const string ReportKey = "finance.liquidity_forecast";
    public const string MetricKey = "projected_cash";
    private const string CheckCode = "report_liquidity_threshold";

    public async Task<IReadOnlyList<ReportMonitorGrantOption>> ListAsync(Guid companyId, CancellationToken ct)
    {
        var available = await grants.ListAsync(companyId, null, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        return available.Where(grant => Eligible(grant, now)).Select(grant =>
        {
            var active = grant.Versions.Single(x => x.Id == grant.ActiveVersionId);
            return new ReportMonitorGrantOption(grant.Id, $"Reporting grant {grant.Id.ToString("N")[..8]}", active.EvidenceFreshnessMinutes, active.ExpiresUtc);
        }).ToArray();
    }

    public async Task ValidateScheduleAsync(Guid companyId, Guid actorUserId, ReportScheduleRequest schedule, CancellationToken ct)
    {
        if (schedule.Monitor is not { } monitor) return;
        if (schedule.ReportKeys.Count != 1 || schedule.ReportKeys[0] != ReportKey ||
            schedule.PeriodPolicy != "current_day" || monitor.MetricKey != MetricKey ||
            string.IsNullOrWhiteSpace(monitor.Currency) || monitor.Currency.Length != 3 || monitor.Currency.Any(c => c is < 'A' or > 'Z') ||
            monitor.AutonomyGrantId == Guid.Empty)
            throw new ReportingException("report_monitor_configuration", "Choose a current-day liquidity forecast, projected cash, currency, and reviewed reporting autonomy grant.");
        await GetGrantAsync(companyId, monitor.AutonomyGrantId, ct);
    }

    public async Task HandleAsync(Guid companyId, Guid actorUserId, ReportRunDetail run, CancellationToken ct)
    {
        if (run.Monitor is not { } monitor) return;
        FinanceAutonomyGrantDto grant;
        try { grant = await GetGrantAsync(companyId, monitor.AutonomyGrantId, ct); }
        catch (ReportingException ex) { await RecordAsync(companyId, actorUserId, run, ex.Code, ex.Message, ct); return; }
        var version = grant.Versions.Single(x => x.Id == grant.ActiveVersionId);
        var observation = Evaluate(run, monitor, clock.GetUtcNow().UtcDateTime, version.EvidenceFreshnessMinutes);
        if (observation.Reason is not null)
        {
            await RecordAsync(companyId, actorUserId, run, "report_monitor_data_unavailable", observation.Reason, ct);
            return;
        }
        var decision = await policy.EvaluateAsync(new(companyId, grant.AgentId, grant.CapabilityId,
            FinanceAutonomyTriggers.BusinessEvent, "read", ReportAgentToolIds.ReadRun,
            EvidenceObservedUtc: observation.ObservedUtc), ct);
        if (!decision.IsAllowed)
        {
            await RecordAsync(companyId, actorUserId, run, decision.ReasonCode, decision.Explanation, ct);
            return;
        }
        var condition = $"liquidity:{run.Summary.ScheduleId:N}:{monitor.Currency}".ToLowerInvariant();
        var entityId = run.Summary.ScheduleId?.ToString("N") ?? run.Summary.Id.ToString("N");
        var insight = await insights.GetByIdentityAsync(companyId, CheckCode, condition, "report_schedule", entityId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (observation.ProjectedCash >= monitor.Threshold)
        {
            if (insight is not null && insight.ObservedUtc <= run.Result!.GeneratedUtc)
            {
                insight.MarkResolved(run.Result.GeneratedUtc, now);
                await insights.SaveChangesAsync(ct);
            }
            await RecordAsync(companyId, actorUserId, run, "report_monitor_within_threshold", "Projected cash is within the configured threshold.", ct);
            return;
        }

        var message = FormattableString.Invariant($"Projected cash at the forecast horizon is {observation.ProjectedCash:G29} {monitor.Currency}, below the configured {monitor.Threshold:G29} threshold.");
        var recommendation = "Review the retained forecast, collection assumptions, and upcoming payment obligations with Laura.";
        var evidence = JsonSerializer.Serialize(new { reportRunId = run.Summary.Id, checksum = run.Summary.Checksum,
            url = $"/finance/reports?companyId={companyId}&runId={run.Summary.Id}", monitor.Currency,
            monitor.Threshold, projectedCash = observation.ProjectedCash, observation.ObservedUtc });
        if (insight is null)
        {
            insight = new(Guid.NewGuid(), companyId, CheckCode, condition, "report_schedule", entityId,
                FinancialCheckSeverity.High, message, recommendation, 1m, "Liquidity forecast", "[]", evidence,
                FinanceInsightStatus.Active, run.Result!.GeneratedUtc, now, now);
            await insights.AddAsync(insight, ct);
        }
        else if (insight.ObservedUtc <= run.Result!.GeneratedUtc)
            insight.Refresh("report_schedule", entityId, FinancialCheckSeverity.High, message, recommendation,
                1m, "Liquidity forecast", "[]", evidence, run.Result.GeneratedUtc, now);
        else return;
        await insights.SaveChangesAsync(ct);
        var trigger = await triggers.ProcessEventAsync(new(companyId, FinanceAutonomyEventTypes.BackgroundWorkCompleted,
            run.Summary.Id.ToString("N"), run.Summary.Checksum!, "report_run", run.Summary.Id.ToString("N"),
            run.Result!.GeneratedUtc, observation.ObservedUtc!.Value, condition, run.Summary.Checksum!,
            "Liquidity report crossed its reviewed threshold", $"report:{run.Summary.Id:N}", grant.CapabilityId, grant.Id), "report-monitor", ct);
        if (trigger.ReasonCode is FinanceAutonomyTriggerReasonCodes.ProcessingFailed or FinanceAutonomyTriggerReasonCodes.LeaseUnavailable)
            throw new InvalidOperationException("The Finance monitoring trigger needs a retry.");
        await RecordAsync(companyId, actorUserId, run, trigger.ReasonCode, trigger.SafeSummary, ct);
    }

    public static LiquidityMonitorObservation Evaluate(ReportRunDetail run, ReportMonitorRule monitor, DateTime now, int freshnessMinutes)
    {
        if (run.Result?.ReportKey != ReportKey || run.Result.Blockers.Count > 0 || run.Result.NativePayload is null)
            return new(null, null, "A complete retained liquidity forecast is required.");
        var source = run.Result.NativePayload.Value.Deserialize<FinanceOperationalReportDto>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (source is null || source.CompanyId != run.Summary.CompanyId || source.CoverageGaps.Count > 0)
            return new(null, null, "The forecast has incomplete source coverage.");
        var total = source.Totals.SingleOrDefault(x => x.Currency == monitor.Currency);
        var cash = source.CashEvidence.Where(x => x.Currency == monitor.Currency).ToArray();
        if (total?.ProjectedCash is null || cash.Length == 0 || cash.Any(x => !x.SourceObservedUtc.HasValue))
            return new(null, null, "Dated starting cash and projected cash are required for this currency.");
        var observed = cash.Min(x => x.SourceObservedUtc!.Value);
        if (freshnessMinutes <= 0 || observed > now || observed < now.AddMinutes(-freshnessMinutes) || source.ObservedAtUtc < now.AddMinutes(-freshnessMinutes))
            return new(null, observed, "Cash evidence is outside the reviewed freshness window.");
        return new(total.ProjectedCash, observed, null);
    }

    private async Task<FinanceAutonomyGrantDto> GetGrantAsync(Guid companyId, Guid grantId, CancellationToken ct)
    {
        FinanceAutonomyGrantDto grant;
        try { grant = await grants.GetAsync(companyId, grantId, ct); }
        catch (KeyNotFoundException) { throw new ReportingException("report_monitor_grant_unavailable", "Choose a reviewed reporting autonomy grant for this company."); }
        if (!Eligible(grant, clock.GetUtcNow().UtcDateTime))
            throw new ReportingException("report_monitor_grant_unavailable", "The active reporting grant must allow business events, background work completion, and the retained report read tool.");
        return grant;
    }

    private static bool Eligible(FinanceAutonomyGrantDto grant, DateTime now)
    {
        var active = grant.Versions.SingleOrDefault(x => x.Id == grant.ActiveVersionId);
        return !(grant.CapabilityId != FinanceAgentCoverageCapabilityIds.LedgerAndFinancialReporting || active is null ||
            active.Status != "active" || active.EffectiveFromUtc > now || active.ExpiresUtc <= now ||
            active.EvidenceFreshnessMinutes <= 0 ||
            !active.AllowedTriggers.Contains(FinanceAutonomyTriggers.BusinessEvent) ||
            !active.AllowedEventTypes.Contains(FinanceAutonomyEventTypes.BackgroundWorkCompleted) ||
            !active.AllowedTools.Contains(ReportAgentToolIds.ReadRun) || !active.AllowedActionClasses.Contains("read"));
    }

    private Task RecordAsync(Guid companyId, Guid actorId, ReportRunDetail run, string outcome, string summary, CancellationToken ct) =>
        audit.WriteAsync(new(companyId, AuditActorTypes.User, actorId, "report.monitor.evaluated", "report_run",
            run.Summary.Id.ToString("N"), outcome, summary, CorrelationId: $"report:{run.Summary.Id:N}"), ct);
}

public sealed record LiquidityMonitorObservation(decimal? ProjectedCash, DateTime? ObservedUtc, string? Reason);
