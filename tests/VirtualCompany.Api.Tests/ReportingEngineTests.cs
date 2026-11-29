using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Operations.Reporting;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Reporting;
using VirtualCompany.Shared.Charts;

namespace VirtualCompany.Api.Tests;

public sealed class ReportingEngineTests
{
    [Fact]
    public async Task Charts_replay_from_retained_evidence_and_invalid_provider_values_fail()
    {
        using var fixture = new Fixture();
        fixture.Provider.IncludeChart = true;
        var queued = await fixture.Service.GenerateAsync(fixture.Company, fixture.Actor, new("test.balance", Empty, "chart"), default);
        await fixture.Service.ExecuteAsync(fixture.Company, queued.Summary.Id, default);
        fixture.Provider.Amount = 999;
        var saved = await fixture.Service.GetRunAsync(fixture.Company, fixture.Actor, queued.Summary.Id, default);
        Assert.Equal(10m, saved.Result!.Charts![0].Series[0].Points[0].Value);
        ReportChartValidation.Validate(saved.Result);
        fixture.Provider.ChartOffset = 1;
        var error = await Assert.ThrowsAsync<ReportingException>(() => fixture.Service.PreviewAsync(fixture.Company,
            fixture.Actor, "test.balance", Empty, default));
        Assert.Equal("report_chart_contract", error.Code);
    }

    [Fact]
    public async Task Scheduled_pack_prefixes_chart_evidence_to_each_child_section()
    {
        using var fixture = new Fixture();
        fixture.Provider.IncludeChart = true;
        var schedule = await fixture.Service.SaveScheduleAsync(fixture.Company, fixture.Actor, null,
            new("Chart pack", ["test.balance", "test.other"], Empty, "UTC", BusinessDays: false), default);
        fixture.Clock.Now = new DateTimeOffset(schedule.NextRunUtc!.Value).AddSeconds(1);
        await fixture.Service.QueueScheduleAsync(fixture.Company, schedule.Id, default);
        var run = await fixture.Db.ReportRuns.IgnoreQueryFilters().SingleAsync();
        await fixture.Service.ExecuteAsync(fixture.Company, run.Id, default);
        var saved = await fixture.Service.GetRunAsync(fixture.Company, fixture.Actor, run.Id, default);
        Assert.Equal("completed", saved.Summary.Status);
        Assert.Equal(2, saved.Result!.Charts!.Count);
        Assert.Equal("test.balance.balance", saved.Result.Charts[0].Series[0].Points[0].ValueSource!.SectionKey);
        Assert.Equal("test.other.balance", saved.Result.Charts[1].Series[0].Points[0].ValueSource!.SectionKey);
        ReportChartValidation.Validate(saved.Result);
    }

    [Fact]
    public async Task Repeated_request_retains_one_run_and_conflicting_input_is_rejected()
    {
        using var fixture = new Fixture();
        var request = new GenerateReportRequest("test.balance", Empty, "same-request");
        var first = await fixture.Service.GenerateAsync(fixture.Company, fixture.Actor, request, default);
        var repeated = await fixture.Service.GenerateAsync(fixture.Company, fixture.Actor, request, default);
        Assert.Equal(first.Summary.Id, repeated.Summary.Id);
        Assert.Single(await fixture.Db.ReportRuns.IgnoreQueryFilters().ToListAsync());
        await Assert.ThrowsAsync<ReportingException>(() => fixture.Service.GenerateAsync(fixture.Company, fixture.Actor,
            request with { Parameters = new(new Dictionary<string, string> { ["period"] = "other" }) }, default));
    }

    [Fact]
    public async Task Result_and_export_reproduce_retained_values_after_source_changes()
    {
        using var fixture = new Fixture();
        var queued = await fixture.Service.GenerateAsync(fixture.Company, fixture.Actor, new("test.balance", Empty, "capture"), default);
        await fixture.Service.ExecuteAsync(fixture.Company, queued.Summary.Id, default);
        var saved = await fixture.Service.GetRunAsync(fixture.Company, fixture.Actor, queued.Summary.Id, default);
        Assert.Equal("completed", saved.Summary.Status);
        fixture.Provider.Amount = 999;
        var opened = await fixture.Service.GetRunAsync(fixture.Company, fixture.Actor, queued.Summary.Id, default);
        Assert.Equal(10m, opened.Result!.Sections.Single().Rows.Single().Cells["amount"].Number);
        var first = await fixture.Service.ExportAsync(fixture.Company, fixture.Actor, queued.Summary.Id, "json", default);
        var second = await fixture.Service.ExportAsync(fixture.Company, fixture.Actor, queued.Summary.Id, "json", default);
        Assert.Equal(first.Checksum, second.Checksum);
        Assert.Equal(first.Content, second.Content);
        Assert.Single(await fixture.Db.ReportArtifacts.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task Revoked_authority_blocks_execution_and_retained_result_reads()
    {
        using var fixture = new Fixture();
        var queued = await fixture.Service.GenerateAsync(fixture.Company, fixture.Actor, new("test.balance", Empty, "revoked"), default);
        fixture.Provider.Authorized = false;
        await fixture.Service.ExecuteAsync(fixture.Company, queued.Summary.Id, default);
        var row = await fixture.Db.ReportRuns.IgnoreQueryFilters().SingleAsync();
        Assert.Equal("failed", row.Status);
        Assert.Equal("report_authority_revoked", row.FailureCode);
        Assert.Equal(0, fixture.Provider.GenerationCount);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.GetRunAsync(fixture.Company, fixture.Actor, row.Id, default));
        Assert.Empty(await fixture.Service.GetHistoryAsync(fixture.Company, fixture.Actor, null, 0, 20, default));
    }

    [Fact]
    public async Task Cross_company_and_actor_requests_are_denied()
    {
        using var fixture = new Fixture();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.GenerateAsync(Guid.NewGuid(), fixture.Actor,
            new("test.balance", Empty, "cross-company"), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.GetCatalogAsync(fixture.Company, Guid.NewGuid(), null, default));
    }

    [Fact]
    public async Task Result_tampering_fails_checksum_before_returning_values()
    {
        using var fixture = new Fixture();
        var run = await fixture.Service.GenerateAsync(fixture.Company, fixture.Actor, new("test.balance", Empty, "tamper"), default);
        await fixture.Service.ExecuteAsync(fixture.Company, run.Summary.Id, default);
        var row = await fixture.Db.ReportRuns.IgnoreQueryFilters().SingleAsync();
        fixture.Db.Entry(row).Property(x => x.ResultJson).CurrentValue = "{}";
        await fixture.Db.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<ReportingException>(() => fixture.Service.GetRunAsync(fixture.Company, fixture.Actor, run.Summary.Id, default));
        Assert.Equal("report_integrity", error.Code);
    }

    [Fact]
    public async Task Scheduled_occurrence_is_durable_and_schedule_edit_uses_expected_version()
    {
        using var fixture = new Fixture();
        var request = new ReportScheduleRequest("Monthly balance", ["test.balance"], Empty, "UTC", BusinessDays: false);
        var schedule = await fixture.Service.SaveScheduleAsync(fixture.Company, fixture.Actor, null, request, default);
        await Assert.ThrowsAsync<ReportingException>(() => fixture.Service.SaveScheduleAsync(fixture.Company, fixture.Actor,
            schedule.Id, request with { ExpectedVersion = 0 }, default));
        fixture.Clock.Now = new DateTimeOffset(schedule.NextRunUtc!.Value).AddSeconds(1);
        await fixture.Service.QueueScheduleAsync(fixture.Company, schedule.Id, default);
        await fixture.Service.QueueScheduleAsync(fixture.Company, schedule.Id, default);
        var run = Assert.Single(await fixture.Db.ReportRuns.IgnoreQueryFilters().ToListAsync());
        Assert.Equal("scheduled", run.Trigger);
        Assert.Equal(schedule.Id, run.ScheduleId);
        Assert.NotNull(run.ScheduleDefinitionJson);
        var paused = await fixture.Service.SaveScheduleAsync(fixture.Company, fixture.Actor, schedule.Id,
            request with { ExpectedVersion = schedule.Version, Enabled = false }, default);
        Assert.False(paused.Enabled);
        Assert.Null(paused.NextRunUtc);
    }

    [Fact]
    public async Task Background_claim_rechecks_membership_after_queueing()
    {
        using var fixture = new Fixture();
        var run = await fixture.Service.GenerateAsync(fixture.Company, fixture.Actor, new("test.balance", Empty, "membership"), default);
        fixture.Membership.Active = false;
        await fixture.Service.ExecuteAsync(fixture.Company, run.Summary.Id, default);
        Assert.Equal("report_authority_revoked", (await fixture.Db.ReportRuns.IgnoreQueryFilters().SingleAsync()).FailureCode);
    }

    [Fact]
    public async Task Corrupt_schedule_is_disabled_so_it_cannot_starve_later_work()
    {
        using var fixture = new Fixture();
        var schedule = await fixture.Service.SaveScheduleAsync(fixture.Company, fixture.Actor, null,
            new("Balance", ["test.balance"], Empty, "UTC", BusinessDays: false), default);
        var row = await fixture.Db.ReportSchedules.IgnoreQueryFilters().SingleAsync();
        fixture.Db.Entry(row).Property(x => x.DefinitionJson).CurrentValue = "{broken";
        await fixture.Db.SaveChangesAsync();
        fixture.Clock.Now = new DateTimeOffset(schedule.NextRunUtc!.Value).AddSeconds(1);
        await fixture.Service.QueueScheduleAsync(fixture.Company, schedule.Id, default);
        Assert.False(row.Enabled);
        Assert.Null(row.NextRunUtc);
        Assert.Equal("invalid_definition", row.LastOutcome);
        Assert.Empty(await fixture.Db.ReportRuns.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public void Business_day_calendar_observes_holidays_and_daily_dst_gaps()
    {
        var monthly = new ReportScheduleRequest("Monthly", ["test.balance"], Empty, "Europe/Stockholm",
            DayOfMonth: 5, Holidays: [new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 6)]);
        Assert.Equal(new DateTime(2026, 1, 9, 8, 0, 0, DateTimeKind.Utc),
            ReportScheduleCalendar.Next(monthly, new DateTime(2025, 12, 31, 23, 59, 0, DateTimeKind.Utc)));
        var daily = monthly with { Frequency = "daily", BusinessDays = false, Hour = 2, Minute = 30, Holidays = [] };
        Assert.Equal(new DateTime(2026, 3, 29, 1, 0, 0, DateTimeKind.Utc),
            ReportScheduleCalendar.Next(daily, new DateTime(2026, 3, 28, 23, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(new DateTime(2026, 10, 25, 0, 30, 0, DateTimeKind.Utc),
            ReportScheduleCalendar.Next(daily, new DateTime(2026, 10, 24, 23, 0, 0, DateTimeKind.Utc)));
    }

    private static readonly ReportParameters Empty = new(new Dictionary<string, string>());
    private sealed class Fixture : IDisposable
    {
        public Guid Company { get; } = Guid.NewGuid();
        public Guid Actor { get; } = Guid.NewGuid();
        public TestClock Clock { get; } = new();
        public TestProvider Provider { get; } = new();
        public TestMembership Membership { get; }
        public VirtualCompanyDbContext Db { get; }
        public ReportingService Service { get; }
        public Fixture()
        {
            Db = new(new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            Membership = new(Company, Actor);
            Service = new(Db, [Provider], [new ReportJsonRenderer()], [], new TestUser(Actor), Membership, new TestAudit(), Clock);
        }
        public void Dispose() => Db.Dispose();
    }
    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class TestProvider : IReportProvider
    {
        public string Module => "test";
        public IReadOnlyCollection<string> ReportKeys => ["test.balance", "test.other"];
        public bool IncludeChart { get; set; }
        public decimal ChartOffset { get; set; }
        public decimal Amount { get; set; } = 10;
        public bool Authorized { get; set; } = true;
        public int GenerationCount { get; private set; }
        public Task AuthorizeAsync(Guid companyId, Guid actorUserId, string reportKey, CancellationToken ct)
        { if (!Authorized) throw new UnauthorizedAccessException(); return Task.CompletedTask; }
        public Task<IReadOnlyList<ReportCatalogEntry>> GetCatalogAsync(Guid companyId, Guid actorUserId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ReportCatalogEntry>>(ReportKeys.Select(key => new ReportCatalogEntry(key, "test", "Balance", "Test evidence", [], ["json"], true, false)).ToArray());
        public Task<ReportResult> GenerateAsync(Guid companyId, Guid actorUserId, string reportKey, ReportParameters parameters, CancellationToken ct)
        {
            GenerationCount++;
            return Task.FromResult(new ReportResult(reportKey, "Balance", DateTime.UtcNow, "management", "test.v1", parameters,
                [new("balance", "Balance", [new("amount", "Amount", "number")], [new("cash", new Dictionary<string, ReportCell> { ["amount"] = new(Number: Amount, Currency: "SEK") })])], [], [], [],
                Charts: IncludeChart ? [new("balance", "Balance", ChartKinds.Bar, [new("amount", "Amount",
                    [new("cash", "Cash", Amount + ChartOffset, ValueSource: new("balance", "cash", "amount"))])], Currency: "SEK")] : null));
        }
        public Task<ReportParameters> ResolveScheduledParametersAsync(Guid companyId, Guid actorUserId, string reportKey,
            ReportParameters parameters, string policy, DateOnly occurrence, CancellationToken ct) => Task.FromResult(parameters);
    }
    private sealed class TestUser(Guid actor) : ICurrentUserAccessor
    {
        public ClaimsPrincipal Principal => new(new ClaimsIdentity([new Claim(CurrentUserClaimTypes.UserId, actor.ToString())], "test"));
        public bool IsAuthenticated => true;
        public Guid? UserId => actor;
        public AuthenticatedUserIdentity Current => new(true, actor, null);
    }
    private sealed class TestMembership(Guid company, Guid actor) : ICompanyMembershipContextResolver
    {
        public bool Active { get; set; } = true;
        public Task<ResolvedCompanyMembershipContext?> ResolveAsync(CancellationToken ct) => ResolveAsync(company, ct);
        public Task<ResolvedCompanyMembershipContext?> ResolveAsync(Guid requested, CancellationToken ct) => Task.FromResult(
            Active && requested == company ? new ResolvedCompanyMembershipContext(Guid.NewGuid(), company, actor, "Test", CompanyMembershipRole.Owner, CompanyMembershipStatus.Active) : null);
    }
    private sealed class TestAudit : IAuditEventWriter
    {
        public Task WriteAsync(AuditEventWriteRequest value, CancellationToken ct) => Task.CompletedTask;
    }
}
