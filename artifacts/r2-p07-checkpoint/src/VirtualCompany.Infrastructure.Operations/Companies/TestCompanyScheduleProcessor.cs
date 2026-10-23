using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

public sealed class TestCompanyScheduleProcessor(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<TestCompanyScheduleProcessor> logger) : ITestCompanyScheduleProcessor
{
    public async Task TickAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var now = clock.GetUtcNow().UtcDateTime;
        // Oldest work first so bounded polling does not starve companies beyond the first page.
        var due = db.TestCompanySchedules.IgnoreQueryFilters().Where(x => x.State == "active" && x.NextDueUtc <= now)
            .Select(x => new { x.CompanyId, At = x.NextDueUtc!.Value });
        var pending = db.TestCompanyScheduleOccurrences.IgnoreQueryFilters().Where(x => x.State == "reserved" || x.State == "running" && x.ClaimExpiresUtc <= now)
            .Select(x => new { x.CompanyId, At = x.UpdatedUtc });
        var companies = await due.Concat(pending).GroupBy(x => x.CompanyId).Select(g => new { CompanyId = g.Key, At = g.Min(x => x.At) })
            .OrderBy(x => x.At).Take(50).Select(x => x.CompanyId).ToListAsync(ct);
        foreach (var companyId in companies)
        {
            try { await ProcessCompanyAsync(companyId, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { logger.LogError(ex, "Test activity polling failed for company {CompanyId}; persisted work will be retried", companyId); }
        }
    }
    public async Task ProcessCompanyAsync(Guid companyId, CancellationToken ct)
    {
        await ReserveAsync(companyId, ct);
        // One claim per schedule, at most ten schedules. Business execution leaves the scheduler transaction before admission.
        for (var i = 0; i < 10; i++)
        {
            var claim = await ClaimAsync(companyId, ct);
            if (claim is null) break;
            await DispatchAsync(claim.Value.Schedule, claim.Value.Occurrence, ct);
        }
    }
    private async Task ReserveAsync(Guid companyId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear(); await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await TestCompanyScheduleLock.AcquireAsync(db, companyId, ct);
            var now = clock.GetUtcNow().UtcDateTime; var budgetDate = DateOnly.FromDateTime(now);
            var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId, ct);
            var schedules = await db.TestCompanySchedules.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && x.State == "active" && x.NextDueUtc <= now).OrderBy(x => x.NextDueUtc).ThenBy(x => x.Id).Take(10).ToListAsync(ct);
            var budgetRows = await db.TestCompanyScheduleOccurrences.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && x.BudgetDateUtc == budgetDate && x.State != "skipped").ToListAsync(ct);
            var companyCount = budgetRows.Sum(x => x.RecordCount);
            foreach (var s in schedules)
            {
                if (profile is null || profile.ExecutionGeneration != s.Generation || profile.ExecutionLifecycle != "active" || s.QuiescedByResetId is not null)
                { s.SetState("paused", now, "schedule_generation_fenced"); continue; }
                try { await TestCompanyScheduleService.RequireOwnerAsync(db, companyId, s.ActorUserId, ct); }
                catch (UnauthorizedAccessException) { s.SetState("paused", now, "schedule_owner_removed"); continue; }
                var slots = TestCompanyScheduleService.Slots(s); var missed = slots.Where(x => x.DueUtc >= s.NextDueUtc && x.DueUtc <= now).ToArray();
                var pending = await db.TestCompanyScheduleOccurrences.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.ScheduleId == s.Id && (x.State == "reserved" || x.State == "running" || x.State == "recovery_required"), ct);
                for (var i = 0; i < missed.Length; i++)
                {
                    var slot = missed[i];
                    var reason = now > s.EndsUtc ? "schedule_window_ended" : i < missed.Length - 1 ? "catch_up_bound" : pending ? "previous_occurrence_pending" :
                        s.ReservedOccurrences >= s.MaximumOccurrences ? "occurrence_limit" :
                        companyCount + s.RecordCount > TestCompanyScheduleCadence.MaximumRecordsPerDay || budgetRows.Where(x => x.ScheduleId == s.Id).Sum(x => x.RecordCount) + s.RecordCount > s.MaximumRecordsPerDay ? "daily_record_limit" : null;
                    var o = new TestCompanyScheduleOccurrence(companyId, s.Id, s.Generation, slot.DueUtc, slot.LocalDate, s.RecordCount, reason, now);
                    db.TestCompanyScheduleOccurrences.Add(o);
                    await scope.ServiceProvider.GetRequiredService<IAuditEventWriter>().WriteAsync(new(companyId, "system", null,
                        "company.test_occurrence_" + o.State, "test_company_schedule_occurrence", o.Id.ToString(), "succeeded",
                        reason ?? "Reserved a bounded occurrence before dispatch.", Metadata: new Dictionary<string, string?>
                        { ["scheduleId"] = s.Id.ToString(), ["dueUtc"] = slot.DueUtc.ToString("O"), ["generation"] = s.Generation.ToString(), ["reason"] = reason }), ct);
                    if (reason is null) { companyCount += s.RecordCount; budgetRows.Add(o); pending = true; }
                    s.Advance(slots.Where(x => x.DueUtc > slot.DueUtc).Select(x => (DateTime?)x.DueUtc).FirstOrDefault(), reason is null, now);
                }
            }
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        });
    }
    private async Task<(TestCompanySchedule Schedule, TestCompanyScheduleOccurrence Occurrence)?> ClaimAsync(Guid companyId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear(); await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await TestCompanyScheduleLock.AcquireAsync(db, companyId, ct); var now = clock.GetUtcNow().UtcDateTime;
            var o = await db.TestCompanyScheduleOccurrences.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && (x.State == "reserved" || x.State == "running" && x.ClaimExpiresUtc <= now)).OrderBy(x => x.DueUtc).FirstOrDefaultAsync(ct);
            if (o is null) return ((TestCompanySchedule, TestCompanyScheduleOccurrence)?)null;
            var s = await db.TestCompanySchedules.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == companyId && x.Id == o.ScheduleId, ct);
            if (s.QuiescedByResetId is not null)
                o.Finish(o.State == "reserved" ? "cancelled" : "recovery_required", "reset_quiesced", now);
            else if (o.State == "running" && o.Attempts >= 3) o.Finish("recovery_required", "automatic_recovery_limit", now);
            else
            {
                await scope.ServiceProvider.GetRequiredService<IAuditEventWriter>().WriteAsync(new(companyId, "system", null,
                    "company.test_occurrence_claimed", "test_company_schedule_occurrence", o.Id.ToString(), "succeeded",
                    "Claimed the original occurrence key; expired internal work recovers without a new business operation.",
                    Metadata: new Dictionary<string, string?> { ["previousState"] = o.State, ["previousReason"] = o.ReasonCode, ["attempt"] = (o.Attempts + 1).ToString() }), ct);
                o.Claim(Guid.NewGuid(), now);
            }
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return o.State == "running" ? (s, o) : ((TestCompanySchedule, TestCompanyScheduleOccurrence)?)null;
        });
    }
    private async Task DispatchAsync(TestCompanySchedule s, TestCompanyScheduleOccurrence o, CancellationToken ct)
    {
        Guid? runId = null; string state = "dispatched"; string? reason = null;
        try
        {
            using var scope = scopes.CreateScope();
            using var tenant = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(s.CompanyId);
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var key = TestCompanyScheduleService.BusinessKey(s, o);
            // A lost acknowledgement recovers the exact committed run, even if policy has since been revoked.
            runId = await db.TestCompanyRuns.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == s.CompanyId && x.ExecutionGeneration == s.Generation && x.IdempotencyKey == key).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
            if (runId is null)
            {
                var boundary = scope.ServiceProvider.GetRequiredService<ITestCompanyExecutionBoundary>();
                var envelope = new TestCompanyExecutionEnvelope(s.CompanyId, s.Generation, s.ActorUserId, key, o.Id);
                runId = await boundary.ExecuteAsync(envelope, "generation", async token =>
                {
                    using var actor = TestCompanyScheduleActorContext.Enter(envelope);
                    await TestCompanyScheduleService.RequireOwnerAsync(db, s.CompanyId, s.ActorUserId, token);
                    TestCompanyScheduleService.VerifyTemplate(scope.ServiceProvider.GetServices<ITestCompanyScenarioExecutor<PopulateTestCompanyRequest, TestCompanyRunDto>>(), s);
                    var handler = TestCompanyScheduleService.Handler(scope.ServiceProvider.GetServices<ITestCompanyScheduledScenario>(), TestCompanyScheduleService.Identity(s));
                    var available = scope.ServiceProvider.GetServices<ITestCompanyScenarioDescriptor>().Any(x => x.Capability.Key == s.ScenarioKey && x.Capability.Version == s.ScenarioVersion && x.Capability.Available);
                    if (!available) throw TestCompanyScheduleService.Invalid("schedule_scenario_unavailable", "This scenario is no longer available.");
                    var input = TestCompanyScheduleService.Input(s);
                    await handler.ValidateAsync(envelope, input, token);
                    return await handler.ExecuteAsync(envelope, input, token);
                }, ct);
            }
        }
        catch (Exception ex) when (ex is TestCompanyException or UnauthorizedAccessException or MailboxProviderExecutionException)
        { state = "failed"; reason = ex is TestCompanyException known ? known.Code : ex is MailboxProviderExecutionException mailbox ? mailbox.Code : "schedule_owner_removed"; }
        catch (Exception ex)
        {
            state = "recovery_required"; reason = "dispatch_acknowledgement_uncertain";
            logger.LogWarning(ex, "Schedule occurrence {OccurrenceId} requires recovery using its retained key", o.Id);
        }
        // Independent scope and token: cancellation cannot erase the durable outcome or authorize another business key.
        using var finishScope = scopes.CreateScope(); var finish = finishScope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        await finish.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            finish.ChangeTracker.Clear(); await using var tx = await finish.Database.BeginTransactionAsync(CancellationToken.None);
            await TestCompanyScheduleLock.AcquireAsync(finish, s.CompanyId, CancellationToken.None);
            var current = await finish.TestCompanyScheduleOccurrences.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == s.CompanyId && x.Id == o.Id);
            if (current.ClaimToken == o.ClaimToken && current.State == "running")
            {
                current.Finish(state, reason, clock.GetUtcNow().UtcDateTime, runId);
                await finishScope.ServiceProvider.GetRequiredService<IAuditEventWriter>().WriteAsync(new(s.CompanyId, "system", null,
                    "company.test_occurrence_" + state, "test_company_schedule_occurrence", o.Id.ToString(), state == "dispatched" ? "succeeded" : "failed",
                    reason ?? "The ordinary scenario run was durably queued; business completion and external receipt remain separate.",
                    Metadata: new Dictionary<string, string?> { ["runId"] = runId?.ToString(), ["attempt"] = o.Attempts.ToString(), ["reason"] = reason }), CancellationToken.None);
            }
            await finish.SaveChangesAsync(); await tx.CommitAsync();
        });
        ct.ThrowIfCancellationRequested();
    }
}
