using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Auditing;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Infrastructure.Finance;
using VirtualCompany.Infrastructure.Operations.Reporting;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Reporting;
using VirtualCompany.Shared.Charts;

namespace VirtualCompany.Api.Tests;

public sealed class ReportingEngineTests
{
    [Fact]
    public async Task Cached_downloads_match_the_readers_language_for_the_same_run()
    {
        using var fixture = new Fixture();
        var run = await fixture.Service.GenerateAsync(fixture.Company, fixture.Actor, new("test.balance", Empty, "languages"), default);
        await fixture.Service.ExecuteAsync(fixture.Company, run.Summary.Id, default);
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            foreach (var language in new[] { "en-GB", "sv-SE", "en-GB", "sv-SE" })
            {
                System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
                var download = await fixture.Service.ExportAsync(fixture.Company, fixture.Actor, run.Summary.Id, "csv", default);
                var expectedLabel = language == "sv-SE" ? "Rapportnyckel" : "Report key";
                Assert.Contains($"\"{expectedLabel}\"", System.Text.Encoding.UTF8.GetString(download.Content));
                var detail = await fixture.Service.GetRunAsync(fixture.Company, fixture.Actor, run.Summary.Id, default);
                Assert.Equal("csv", Assert.Single(detail.Artifacts).Format);
            }
            Assert.Equal(2, await fixture.Db.ReportArtifacts.IgnoreQueryFilters().CountAsync());
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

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
    public async Task Agent_generation_uses_the_durable_report_engine_and_retains_the_original_result()
    {
        const string key = "finance.profit_loss";
        using var fixture = new Fixture(new TestProvider { Module = "finance", ReportKeys = [key] });
        var tool = new FinanceReportingAgentReadService(fixture.Service);
        var request = new InternalToolExecutionRequest(ReportAgentToolIds.Generate,
            new(fixture.Company, Guid.NewGuid(), Guid.NewGuid(), ToolActionType.Execute, "finance",
                ActorUserId: fixture.Actor, ApprovedRequestId: Guid.NewGuid()),
            new Dictionary<string, JsonNode?> { ["reportKey"] = key, ["parameters"] = new JsonObject() });

        var queued = await tool.ExecuteAsync(request, default);
        Assert.True(queued.Success, queued.UserSafeSummary);
        Assert.Equal("queued", queued.Metadata["status"]!.GetValue<string>());
        var runId = queued.Metadata["runId"]!.GetValue<Guid>();
        Assert.Equal(runId, (await tool.ExecuteAsync(request, default)).Metadata["runId"]!.GetValue<Guid>());
        Assert.Single(await fixture.Db.ReportRuns.IgnoreQueryFilters().ToListAsync());
        Assert.Equal(0, fixture.Provider.GenerationCount);

        await fixture.Service.ExecuteAsync(fixture.Company, runId, default);
        fixture.Provider.Amount = 999;
        var read = request with
        {
            ToolName = ReportAgentToolIds.ReadRun,
            Context = request.Context with { ActionType = ToolActionType.Read },
            Payload = new Dictionary<string, JsonNode?> { ["runId"] = JsonValue.Create(runId) }
        };
        var saved = await tool.ExecuteAsync(read, default);
        Assert.True(saved.Success, saved.UserSafeSummary);
        Assert.Equal("completed", saved.Metadata["status"]!.GetValue<string>());
        Assert.NotEmpty(saved.Metadata["checksum"]!.GetValue<string>());
        Assert.Equal("SEK", saved.Metadata["currencies"]![0]!.GetValue<string>());
        Assert.Equal(10m, saved.Data["report"]!["sections"]![0]!["rows"]![0]!["cells"]!["amount"]!["number"]!.GetValue<decimal>());
        Assert.Equal(1, fixture.Provider.GenerationCount);

        var resolver = new FinancePlanningEntityResolver(fixture.Db, fixture.Service, new TestUser(fixture.Actor), fixture.Membership);
        var reference = new FinanceEntityResolutionRequest(fixture.Company, FinancePlanningReferenceTypes.ReportRun, runId.ToString("D"), 1);
        var resolved = Assert.Single((await resolver.ResolveAsync(reference, default)).Candidates);
        Assert.Equal(runId.ToString("D"), resolved.EntityId);
        Assert.Contains(saved.Metadata["checksum"]!.GetValue<string>(), resolved.SourceVersion);

        var otherCompany = read with { Context = read.Context with { CompanyId = Guid.NewGuid() } };
        Assert.Equal("report_access_denied", (await tool.ExecuteAsync(otherCompany, default)).ErrorCode);
        Assert.Empty((await resolver.ResolveAsync(reference with { CompanyId = otherCompany.CompanyId }, default)).Candidates);
    }

    [Fact]
    public async Task Planning_invoice_draft_reference_requires_accounting_view_and_exact_company_and_id()
    {
        using var fixture = new Fixture();
        var date = new DateOnly(2026, 1, 1);
        var draft = new CustomerInvoiceDraft(Guid.NewGuid(), fixture.Company, Guid.NewGuid(), CustomerInvoiceDraftDocumentTypes.Invoice,
            date, date, date.AddDays(30), "SEK", CustomerBillingPaymentTermKinds.FixedDays, 30, null, null, null,
            CustomerBillingDeliveryChannels.Email, CustomerInvoiceDraftSourceKinds.User, null, fixture.Actor, fixture.Clock.Now.UtcDateTime);
        fixture.Db.CustomerInvoiceDrafts.Add(draft);
        await fixture.Db.SaveChangesAsync();

        var resolver = new FinancePlanningEntityResolver(fixture.Db, fixture.Service, new TestUser(fixture.Actor), fixture.Membership);
        var reference = new FinanceEntityResolutionRequest(fixture.Company, FinancePlanningReferenceTypes.CustomerInvoiceDraft,
            draft.Id.ToString("D"), 1);
        var match = Assert.Single((await resolver.ResolveAsync(reference, default)).Candidates);
        Assert.Equal(draft.Id.ToString("D"), match.EntityId);
        Assert.StartsWith($"{draft.Version}:", match.SourceVersion);
        Assert.Empty((await resolver.ResolveAsync(reference with { CompanyId = Guid.NewGuid() }, default)).Candidates);
        Assert.Empty((await resolver.ResolveAsync(reference with { ReferenceValue = "draft" }, default)).Candidates);

        fixture.Membership.Role = CompanyMembershipRole.Employee;
        Assert.Empty((await resolver.ResolveAsync(reference, default)).Candidates);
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
    public async Task Finance_agent_schedule_changes_require_approval_and_replay_the_committed_version()
    {
        const string key = "finance.profit_loss";
        using var fixture = new Fixture(new TestProvider { Module = "finance", ReportKeys = [key] });
        var tool = new FinanceReportingAgentReadService(fixture.Service);
        var create = new InternalToolExecutionRequest(ReportAgentToolIds.CreateSchedule,
            new(fixture.Company, Guid.NewGuid(), Guid.NewGuid(), ToolActionType.Execute, "finance", ActorUserId: fixture.Actor),
            new Dictionary<string, JsonNode?>
            {
                ["name"] = "Monthly statement", ["reportKeys"] = new JsonArray(key), ["timeZoneId"] = "UTC",
                ["dayOfMonth"] = 5, ["hour"] = 9, ["minute"] = 30, ["businessDays"] = false,
                ["periodPolicy"] = "previous_month", ["frequency"] = "monthly"
            });
        Assert.Equal("report_schedule_approval_required", (await tool.ExecuteAsync(create, default)).ErrorCode);
        Assert.Empty(await fixture.Db.ReportSchedules.IgnoreQueryFilters().ToListAsync());
        create = create with { Context = create.Context with { ApprovedRequestId = Guid.NewGuid() } };
        var created = await tool.ExecuteAsync(create, default);
        Assert.True(created.Success, created.UserSafeSummary);
        var id = created.Metadata["scheduleId"]!.GetValue<Guid>();
        var createVersion = created.Metadata["scheduleVersion"]!.GetValue<int>();

        InternalToolExecutionRequest NextCommand(string operation, int version) => new(operation,
            new(fixture.Company, create.AgentId, Guid.NewGuid(), ToolActionType.Execute, "finance",
                ActorUserId: fixture.Actor, ApprovedRequestId: Guid.NewGuid()),
            new Dictionary<string, JsonNode?> { ["scheduleId"] = JsonValue.Create(id), ["expectedVersion"] = version });
        var pause = NextCommand(ReportAgentToolIds.PauseSchedule, createVersion);
        var boundPause = new ToolExecutionAttempt(pause.ExecutionId, pause.CompanyId, pause.AgentId, pause.ToolName,
            ToolActionType.Execute, pause.Scope, new Dictionary<string, JsonNode?>(pause.Payload));
        boundPause.MarkAwaitingApproval(pause.ApprovedRequestId!.Value, new Dictionary<string, JsonNode?>());
        var approvedTarget = await FinanceApprovalContinuationBinding.BuildTargetSnapshotAsync(fixture.Db, boundPause, default);
        Assert.True(Assert.Single(approvedTarget)!["exists"]!.GetValue<bool>());
        var paused = await tool.ExecuteAsync(pause, default);
        Assert.True(paused.Success, paused.UserSafeSummary);
        Assert.Equal("paused", paused.Metadata["status"]!.GetValue<string>());
        Assert.Null(paused.Data["report"]!["change"]!["nextRunUtc"]);
        var pauseVersion = paused.Metadata["scheduleVersion"]!.GetValue<int>();

        var stale = NextCommand(ReportAgentToolIds.ResumeSchedule, createVersion);
        Assert.Equal("report_schedule_conflict", (await tool.ExecuteAsync(stale, default)).ErrorCode);
        var update = NextCommand(ReportAgentToolIds.UpdateSchedule, pauseVersion);
        update = update with { Payload = new Dictionary<string, JsonNode?>(update.Payload) { ["minute"] = 45 } };
        var updated = await tool.ExecuteAsync(update, default);
        Assert.True(updated.Success, updated.UserSafeSummary);
        Assert.Equal("paused", updated.Metadata["status"]!.GetValue<string>());

        var resumed = await tool.ExecuteAsync(NextCommand(ReportAgentToolIds.ResumeSchedule, updated.Metadata["scheduleVersion"]!.GetValue<int>()), default);
        Assert.True(resumed.Success, resumed.UserSafeSummary);
        Assert.Equal("active", resumed.Metadata["status"]!.GetValue<string>());
        Assert.NotNull(resumed.Data["report"]!["change"]!["nextRunUtc"]);
        var replay = await tool.ExecuteAsync(pause, default);
        Assert.True(replay.Success, replay.UserSafeSummary);
        Assert.True(replay.Data["report"]!["change"]!["replayed"]!.GetValue<bool>());
        Assert.Equal(pauseVersion, replay.Metadata["scheduleVersion"]!.GetValue<int>());
        Assert.Equal("paused", replay.Metadata["status"]!.GetValue<string>());
        var retriedTarget = await FinanceApprovalContinuationBinding.BuildTargetSnapshotAsync(fixture.Db, boundPause, default);
        Assert.Equal(FinanceApprovalContinuationBinding.ComputeTargetSnapshotHash(approvedTarget),
            FinanceApprovalContinuationBinding.ComputeTargetSnapshotHash(retriedTarget));
        var changedPayload = pause with
        {
            Payload = new Dictionary<string, JsonNode?>(pause.Payload) { ["expectedVersion"] = pauseVersion }
        };
        Assert.Equal("report_schedule_request_conflict", (await tool.ExecuteAsync(changedPayload, default)).ErrorCode);
        Assert.True((await tool.ExecuteAsync(create, default)).Data["report"]!["change"]!["replayed"]!.GetValue<bool>());

        var current = Assert.Single(await fixture.Service.GetSchedulesAsync(fixture.Company, fixture.Actor, default));
        Assert.True(current.Enabled);
        Assert.Equal("Monthly statement", current.Name);
        Assert.Equal(45, current.Minute);
        Assert.Equal(key, Assert.Single(current.ReportKeys));
        Assert.Equal(4, await fixture.Db.AuditEvents.IgnoreQueryFilters().CountAsync(x => x.Action == "report.schedule.finance_agent_saved"));
        fixture.Clock.Now = new DateTimeOffset(current.NextRunUtc!.Value).AddSeconds(1);
        await fixture.Service.QueueScheduleAsync(fixture.Company, id, default);
        Assert.Equal(id, Assert.Single(await fixture.Db.ReportRuns.IgnoreQueryFilters().ToListAsync()).ScheduleId);
    }

    [Fact]
    public async Task Finance_schedule_lookup_requires_owner_company_and_finance_only_report_scope()
    {
        const string key = "finance.profit_loss";
        using var fixture = new Fixture(new TestProvider { Module = "finance", ReportKeys = [key, "test.other"] });
        var regular = await fixture.Service.SaveScheduleAsync(fixture.Company, fixture.Actor, null, new("Finance", [key], Empty, "UTC"), default);
        var mixed = await fixture.Service.SaveScheduleAsync(fixture.Company, fixture.Actor, null, new("Mixed", [key, "test.other"], Empty, "UTC"), default);
        var tool = new FinanceReportingAgentReadService(fixture.Service);
        InternalToolExecutionRequest Read(string operation, Guid company, Guid actor, Guid? id = null) => new(operation,
            new(company, Guid.NewGuid(), Guid.NewGuid(), ToolActionType.Read, "finance", ActorUserId: actor),
            id is null ? new Dictionary<string, JsonNode?>() :
                new Dictionary<string, JsonNode?> { ["scheduleId"] = JsonValue.Create(id.Value) });
        var list = await tool.ExecuteAsync(Read(ReportAgentToolIds.ListSchedules, fixture.Company, fixture.Actor), default);
        Assert.True(list.Success, list.UserSafeSummary);
        Assert.Single(list.Data["report"]!["schedules"]!.AsArray());
        Assert.True((await tool.ExecuteAsync(Read(ReportAgentToolIds.ReadSchedule, fixture.Company, fixture.Actor, regular.Id), default)).Success);
        Assert.Equal("report_schedule_not_found", (await tool.ExecuteAsync(Read(ReportAgentToolIds.ReadSchedule, fixture.Company, fixture.Actor, mixed.Id), default)).ErrorCode);
        Assert.Equal("report_access_denied", (await tool.ExecuteAsync(Read(ReportAgentToolIds.ReadSchedule, Guid.NewGuid(), fixture.Actor, regular.Id), default)).ErrorCode);
        var otherActor = Guid.NewGuid();
        var other = new FinanceReportingAgentReadService(new ReportingService(fixture.Db, [fixture.Provider], [], [],
            new TestUser(otherActor), new TestMembership(fixture.Company, otherActor), new AuditEventWriter(fixture.Db), fixture.Clock));
        Assert.Equal("report_schedule_not_found", (await other.ExecuteAsync(Read(ReportAgentToolIds.ReadSchedule, fixture.Company, otherActor, regular.Id), default)).ErrorCode);
        var otherPause = new InternalToolExecutionRequest(ReportAgentToolIds.PauseSchedule,
            new(fixture.Company, Guid.NewGuid(), Guid.NewGuid(), ToolActionType.Execute, "finance",
                ActorUserId: otherActor, ApprovedRequestId: Guid.NewGuid()),
            new Dictionary<string, JsonNode?> { ["scheduleId"] = JsonValue.Create(regular.Id), ["expectedVersion"] = regular.Version });
        Assert.Equal("report_schedule_not_found", (await other.ExecuteAsync(otherPause, default)).ErrorCode);

        var resolver = new FinancePlanningEntityResolver(fixture.Db, fixture.Service, new TestUser(fixture.Actor),
            fixture.Membership, clock: fixture.Clock);
        var reference = new FinanceEntityResolutionRequest(fixture.Company, FinancePlanningReferenceTypes.ReportSchedule, regular.Id.ToString("D"), 1);
        Assert.Equal(regular.Version.ToString(), Assert.Single((await resolver.ResolveAsync(reference, default)).Candidates).SourceVersion);
        Assert.Empty((await resolver.ResolveAsync(reference with { ReferenceValue = mixed.Id.ToString("D") }, default)).Candidates);
    }

    [Fact]
    public async Task Finance_agent_export_reuses_the_saved_artifact_without_recalculating_the_report()
    {
        const string key = "finance.profit_loss";
        using var fixture = new Fixture(new TestProvider { Module = "finance", ReportKeys = [key, "test.other"] });
        var tool = new FinanceReportingAgentReadService(fixture.Service);
        var run = await fixture.Service.GenerateAsync(fixture.Company, fixture.Actor, new(key, Empty, "export"), default);
        var request = new InternalToolExecutionRequest(ReportAgentToolIds.ExportRun,
            new(fixture.Company, Guid.NewGuid(), Guid.NewGuid(), ToolActionType.Read, "finance", ActorUserId: fixture.Actor),
            new Dictionary<string, JsonNode?> { ["runId"] = JsonValue.Create(run.Summary.Id), ["format"] = "csv" });
        Assert.Equal("report_not_complete", (await tool.ExecuteAsync(request, default)).ErrorCode);
        await fixture.Service.ExecuteAsync(fixture.Company, run.Summary.Id, default);
        var existing = await fixture.Service.ExportAsync(fixture.Company, fixture.Actor, run.Summary.Id, "csv", default);
        fixture.Provider.Amount = 999;
        var output = await tool.ExecuteAsync(request, default);
        Assert.True(output.Success, output.UserSafeSummary);
        Assert.Equal(existing.Checksum, output.Data["report"]!["artifactChecksum"]!.GetValue<string>());
        Assert.Equal(run.Summary.Id, output.Data["report"]!["runId"]!.GetValue<Guid>());
        Assert.Equal(1, await fixture.Db.ReportArtifacts.IgnoreQueryFilters().CountAsync());
        Assert.Equal(1, fixture.Provider.GenerationCount);
        Assert.Equal("report_access_denied", (await tool.ExecuteAsync(request with { Context = request.Context with { CompanyId = Guid.NewGuid() } }, default)).ErrorCode);
        var nonFinance = await fixture.Service.GenerateAsync(fixture.Company, fixture.Actor, new("test.other", Empty, "other-export"), default);
        Assert.Equal("finance_report_required", (await tool.ExecuteAsync(request with
        {
            Payload = new Dictionary<string, JsonNode?> { ["runId"] = JsonValue.Create(nonFinance.Summary.Id), ["format"] = "csv" }
        }, default)).ErrorCode);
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
        public TestProvider Provider { get; }
        public TestMembership Membership { get; }
        public VirtualCompanyDbContext Db { get; }
        public ReportingService Service { get; }
        public Fixture(TestProvider? provider = null)
        {
            Provider = provider ?? new TestProvider();
            Db = new(new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            Membership = new(Company, Actor);
            Service = new(Db, [Provider], [new ReportJsonRenderer(), new ReportCsvRenderer()], [], new TestUser(Actor), Membership, new AuditEventWriter(Db), Clock);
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
        public string Module { get; init; } = "test";
        public IReadOnlyCollection<string> ReportKeys { get; init; } = ["test.balance", "test.other"];
        public bool IncludeChart { get; set; }
        public decimal ChartOffset { get; set; }
        public decimal Amount { get; set; } = 10;
        public bool Authorized { get; set; } = true;
        public int GenerationCount { get; private set; }
        public Task AuthorizeAsync(Guid companyId, Guid actorUserId, string reportKey, CancellationToken ct)
        { if (!Authorized) throw new UnauthorizedAccessException(); return Task.CompletedTask; }
        public Task<IReadOnlyList<ReportCatalogEntry>> GetCatalogAsync(Guid companyId, Guid actorUserId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ReportCatalogEntry>>(ReportKeys.Select(key => new ReportCatalogEntry(key, Module, "Balance", "Test evidence", [], ["json"], true, false)).ToArray());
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
        public CompanyMembershipRole Role { get; set; } = CompanyMembershipRole.Owner;
        public Task<ResolvedCompanyMembershipContext?> ResolveAsync(CancellationToken ct) => ResolveAsync(company, ct);
        public Task<ResolvedCompanyMembershipContext?> ResolveAsync(Guid requested, CancellationToken ct) => Task.FromResult(
            Active && requested == company ? new ResolvedCompanyMembershipContext(Guid.NewGuid(), company, actor, "Test", Role, CompanyMembershipStatus.Active) : null);
    }
}
