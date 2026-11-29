using System.Text.Json;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Operations.Reporting;
using VirtualCompany.Shared.Reporting;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed class FinanceLiquidityReportMonitorDispatchTests
{
    private static readonly DateTime Now = new(2026, 11, 12, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Below_threshold_retains_evidence_and_targets_exact_reviewed_grant()
    {
        var fixture = new Fixture();
        var run = fixture.Forecast(400m);
        await fixture.Monitor.HandleAsync(fixture.Company, fixture.Actor, run, default);
        var insight = Assert.Single(fixture.Insights.Items);
        Assert.Equal(FinanceInsightStatus.Active, insight.Status);
        Assert.Equal(fixture.Company, insight.CompanyId);
        using var evidence = JsonDocument.Parse(insight.MetadataJson);
        Assert.Equal(run.Summary.Id, evidence.RootElement.GetProperty("reportRunId").GetGuid());
        Assert.Equal(run.Summary.Checksum, evidence.RootElement.GetProperty("checksum").GetString());
        Assert.Equal(400m, evidence.RootElement.GetProperty("projectedCash").GetDecimal());
        var signal = Assert.Single(fixture.Triggers.Signals);
        Assert.Equal(fixture.Grants.Grant.Id, signal.GrantId);
        Assert.Equal(fixture.Grants.Grant.CapabilityId, signal.CapabilityId);
        Assert.Equal(fixture.Company, signal.CompanyId);
        Assert.Equal(FinanceAutonomyEventTypes.BackgroundWorkCompleted, signal.EventType);
        Assert.Equal(run.Summary.Id.ToString("N"), signal.SourceEventId);
        Assert.Equal(run.Summary.Checksum, signal.SourceEventVersion);
        Assert.Equal(run.Summary.Checksum, signal.ContentHash);
        var request = Assert.Single(fixture.Policy.Requests);
        Assert.Equal(fixture.Grants.Grant.AgentId, request.AgentId);
        Assert.Equal(ReportAgentToolIds.ReadRun, request.ToolName);
        Assert.Equal(FinanceAutonomyTriggers.BusinessEvent, request.Trigger);
    }

    [Fact]
    public async Task Repeated_run_preserves_insight_and_stable_trigger_identity()
    {
        var fixture = new Fixture();
        var run = fixture.Forecast(400m);
        await fixture.Monitor.HandleAsync(fixture.Company, fixture.Actor, run, default);
        var id = Assert.Single(fixture.Insights.Items).Id;
        await fixture.Monitor.HandleAsync(fixture.Company, fixture.Actor, run, default);
        Assert.Equal(id, Assert.Single(fixture.Insights.Items).Id);
        Assert.Equal(2, fixture.Triggers.Signals.Count);
        Assert.Equal(fixture.Triggers.Signals[0], fixture.Triggers.Signals[1]);
        Assert.Equal(FinanceAutonomyTriggerReasonCodes.Duplicate, fixture.Audit.Events.Last().Outcome);
    }

    [Fact]
    public async Task Recovery_resolves_same_insight_without_new_autonomous_dispatch()
    {
        var fixture = new Fixture();
        await fixture.Monitor.HandleAsync(fixture.Company, fixture.Actor, fixture.Forecast(400m), default);
        var recovery = fixture.Forecast(600m);
        await fixture.Monitor.HandleAsync(fixture.Company, fixture.Actor, recovery, default);
        var insight = Assert.Single(fixture.Insights.Items);
        Assert.Equal(FinanceInsightStatus.Resolved, insight.Status);
        Assert.Equal(Now, insight.ResolvedUtc);
        Assert.Single(fixture.Triggers.Signals);
        Assert.Equal("report_monitor_within_threshold", fixture.Audit.Events.Last().Outcome);
    }

    [Fact]
    public async Task Revoked_grant_suppresses_insight_and_dispatch_before_policy_evaluation()
    {
        var fixture = new Fixture();
        fixture.Grants.Grant = fixture.Grants.Grant with { ActiveVersionId = null };
        await fixture.Monitor.HandleAsync(fixture.Company, fixture.Actor, fixture.Forecast(400m), default);
        Assert.Empty(fixture.Insights.Items);
        Assert.Empty(fixture.Triggers.Signals);
        Assert.Empty(fixture.Policy.Requests);
        Assert.Equal("report_monitor_grant_unavailable", Assert.Single(fixture.Audit.Events).Outcome);
    }

    [Fact]
    public async Task Current_policy_denial_suppresses_retained_insight_and_dispatch()
    {
        var fixture = new Fixture();
        fixture.Policy.Allowed = false;
        await fixture.Monitor.HandleAsync(fixture.Company, fixture.Actor, fixture.Forecast(400m), default);
        Assert.Empty(fixture.Insights.Items);
        Assert.Empty(fixture.Triggers.Signals);
        Assert.Equal(FinanceAutonomyDecisionReasonCodes.CompanyPaused, Assert.Single(fixture.Audit.Events).Outcome);
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("tool_denied")]
    [InlineData("missing_freshness")]
    public async Task Grant_picker_excludes_unusable_reviewed_grants(string restriction)
    {
        var fixture = new Fixture();
        Assert.Equal(fixture.Grants.Grant.Id, Assert.Single(await fixture.Monitor.ListAsync(fixture.Company, default)).Id);
        var version = fixture.Grants.Grant.Versions.Single();
        version = restriction switch
        {
            "expired" => version with { ExpiresUtc = Now.AddMinutes(-1) },
            "tool_denied" => version with { AllowedTools = [] },
            _ => version with { EvidenceFreshnessMinutes = 0 }
        };
        fixture.Grants.Grant = fixture.Grants.Grant with { Versions = [version] };
        Assert.Empty(await fixture.Monitor.ListAsync(fixture.Company, default));
    }

    private sealed class Fixture
    {
        public Guid Company { get; } = Guid.NewGuid();
        public Guid Actor { get; } = Guid.NewGuid();
        private Guid Schedule { get; } = Guid.NewGuid();
        public Grants Grants { get; }
        public Policy Policy { get; } = new();
        public Triggers Triggers { get; } = new();
        public Insights Insights { get; } = new();
        public Audit Audit { get; } = new();
        public FinanceLiquidityReportMonitor Monitor { get; }
        public Fixture()
        {
            var version = new FinanceAutonomyGrantVersionDto(Guid.NewGuid(), 1, "read_monitor", "active",
                [FinanceAutonomyTriggers.BusinessEvent], ["read"], [ReportAgentToolIds.ReadRun], 10, null, 10,
                null, "Europe/Stockholm", "00:00", "23:59", 60, "no_confirmation", "finance",
                Now.AddDays(-1), Now.AddDays(1), "catalog-v1", "policy-hash", "authority-v1", "authority-hash",
                Actor, Now.AddDays(-1), Actor, "Reviewed", Now.AddDays(-1), Now.AddDays(-1), null, null, null,
                [FinanceAutonomyEventTypes.BackgroundWorkCompleted], 0, 10, 0, "latest", 1, 1440);
            Grants = new(new(Guid.NewGuid(), Company, Guid.NewGuid(), FinanceAgentCoverageCapabilityIds.LedgerAndFinancialReporting,
                version.Id, 1, 1, Now.AddDays(-1), Now.AddDays(-1), [version]));
            Monitor = new(Grants, Policy, Triggers, Insights, Audit, new Clock());
        }
        public ReportRunDetail Forecast(decimal cash)
        {
            var run = ReportRendererTests.Run();
            var native = new FinanceOperationalReportDto(Company, DateOnly.FromDateTime(Now), Now,
                DateOnly.FromDateTime(Now.AddDays(14)), "Europe/Stockholm", "forecast-v1", "Horizon cash", "Recorded obligations",
                "SEK", null, [], [], [new("SEK", 100m, 0m, 700m, 0m, 1000m, 100m, 700m, cash)],
                [new(Guid.NewGuid(), "Bank", 1000m, "SEK", Now.AddMinutes(-10), "Recorded balance")], []);
            return run with
            {
                Summary = run.Summary with { CompanyId = Company, ScheduleId = Schedule, ReportKey = FinanceLiquidityReportMonitor.ReportKey },
                Result = run.Result! with { ReportKey = FinanceLiquidityReportMonitor.ReportKey, NativePayload = JsonSerializer.SerializeToElement(native) },
                Monitor = new("projected_cash", "SEK", 500m, Grants.Grant.Id)
            };
        }
    }
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => new(Now); }
    private sealed class Audit : IAuditEventWriter
    {
        public List<AuditEventWriteRequest> Events { get; } = [];
        public Task WriteAsync(AuditEventWriteRequest item, CancellationToken ct) { Events.Add(item); return Task.CompletedTask; }
    }
    private sealed class Policy : IFinanceAutonomyPolicyEvaluator
    {
        public bool Allowed { get; set; } = true;
        public List<FinanceAutonomyEvaluationRequest> Requests { get; } = [];
        public Task<FinanceAutonomyDecisionDto> EvaluateAsync(FinanceAutonomyEvaluationRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new FinanceAutonomyDecisionDto(Allowed,
                Allowed ? FinanceAutonomyDecisionReasonCodes.Allowed : FinanceAutonomyDecisionReasonCodes.CompanyPaused,
                "Reviewed decision", null, null, null, "read_monitor", false, false, 10, 10, null, "v1", null, null, null, Now));
        }
    }
    private sealed class Triggers : IFinanceAutonomyTriggerService
    {
        public List<FinanceAutonomyEventSignal> Signals { get; } = [];
        public Task<FinanceAutonomyTriggerProcessResult> ProcessEventAsync(FinanceAutonomyEventSignal signal, string workerId, CancellationToken ct)
        {
            var duplicate = Signals.Contains(signal);
            Signals.Add(signal);
            return Task.FromResult(new FinanceAutonomyTriggerProcessResult(true, duplicate, false, null,
                duplicate ? FinanceAutonomyTriggerReasonCodes.Duplicate : FinanceAutonomyTriggerReasonCodes.Processed, "Evaluated"));
        }
        public Task<FinanceAutonomyTriggerBatchResult> ProcessDueSchedulesAsync(DateTime now, string worker, int size, CancellationToken ct) => throw new NotSupportedException();
        public Task<FinanceAutonomyTriggerQueryResult> GetOperationalStateAsync(Guid company, int take, CancellationToken ct) => throw new NotSupportedException();
        public Task<FinanceAutonomyTriggerCursorDto> RetryDeadLetterAsync(Guid company, Guid cursor, long version, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class Insights : IFinanceAgentInsightRepository
    {
        public List<FinanceAgentInsight> Items { get; } = [];
        public Task<FinanceAgentInsight?> GetByIdentityAsync(Guid company, string check, string condition, string type, string id, CancellationToken ct) =>
            Task.FromResult(Items.SingleOrDefault(x => x.CompanyId == company && x.CheckCode == check && x.ConditionKey == condition && x.EntityType == type && x.EntityId == id));
        public Task AddAsync(FinanceAgentInsight insight, CancellationToken ct) { Items.Add(insight); return Task.CompletedTask; }
        public Task SaveChangesAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<FinanceAgentInsight>> ListByCheckCodesAsync(Guid company, IReadOnlyList<string> checks, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<FinanceAgentInsight>> ListAsync(Guid company, bool resolved, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<FinanceAgentInsight>> QueryAsync(GetNormalizedFinanceInsightsQuery query, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class Grants(FinanceAutonomyGrantDto grant) : IFinanceAutonomyGrantService
    {
        public FinanceAutonomyGrantDto Grant { get; set; } = grant;
        public Task<FinanceAutonomyGrantDto> GetAsync(Guid company, Guid id, CancellationToken ct) =>
            company == Grant.CompanyId && id == Grant.Id ? Task.FromResult(Grant) : throw new KeyNotFoundException();
        public Task<IReadOnlyList<FinanceAutonomyGrantDto>> ListAsync(Guid company, Guid? agent, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FinanceAutonomyGrantDto>>(company == Grant.CompanyId ? [Grant] : []);
        public Task<FinanceAutonomyGrantDto> CreateAsync(Guid company, CreateFinanceAutonomyGrantCommand command, CancellationToken ct) => throw new NotSupportedException();
        public Task<FinanceAutonomyGrantDto> CreateVersionAsync(Guid company, Guid id, CreateFinanceAutonomyGrantVersionCommand command, CancellationToken ct) => throw new NotSupportedException();
        public Task<FinanceAutonomyGrantDto> ActivateAsync(Guid company, Guid id, Guid version, ActivateFinanceAutonomyGrantVersionCommand command, CancellationToken ct) => throw new NotSupportedException();
        public Task<FinanceAutonomyGrantDto> RevokeAsync(Guid company, Guid id, RevokeFinanceAutonomyGrantCommand command, CancellationToken ct) => throw new NotSupportedException();
        public Task<FinanceAutonomyControlDto> SetControlAsync(Guid company, SetFinanceAutonomyControlCommand command, CancellationToken ct) => throw new NotSupportedException();
        public Task<FinanceAutonomyPolicySnapshotDto> GetEffectivePolicyAsync(Guid company, Guid agent, string capability, CancellationToken ct) => throw new NotSupportedException();
    }
}
