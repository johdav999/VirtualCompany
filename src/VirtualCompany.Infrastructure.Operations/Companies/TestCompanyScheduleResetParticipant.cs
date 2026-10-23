using System.Data;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

public sealed class TestCompanyScheduleResetParticipant(VirtualCompanyDbContext db, TimeProvider clock) : ITestCompanyResetParticipant
{
    public string Key => "test_company_schedules";
    public async Task<TestCompanyResetParticipantPreview> PreviewAsync(TestCompanyExecutionEnvelope envelope, CancellationToken ct)
    {
        await TestCompanyScheduleService.RequireOwnerAsync(db, envelope.CompanyId, envelope.ActorUserId, ct);
        var schedules = await db.TestCompanySchedules.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == envelope.CompanyId && x.Generation == envelope.Generation).OrderBy(x => x.Id).ToListAsync(ct);
        var occurrences = await db.TestCompanyScheduleOccurrences.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == envelope.CompanyId && x.Generation == envelope.Generation).OrderBy(x => x.Id).ToListAsync(ct);
        var runIds = occurrences.Where(x => x.RunId.HasValue).Select(x => x.RunId!.Value).ToArray();
        var pendingRuns = await db.TestCompanyRuns.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == envelope.CompanyId && runIds.Contains(x.Id) && x.Status != "completed" && x.Status != "failed" && x.Status != "cancelled").OrderBy(x => x.Id).ToListAsync(ct);
        var blockers = occurrences.Where(x => x.State is "running" or "recovery_required").Select(x => $"occurrence:{x.Id:D}:{x.State}")
            .Concat(pendingRuns.Select(x => $"run:{x.Id:D}:{x.Status}:owning_workflow_must_drain")).ToArray();
        return new(Key, blockers.Length == 0,
            TestCompanyPopulationTemplateV1.Hash(string.Join(';', schedules.Select(x => $"{x.Id}:{x.Version}:{x.State}")) + "|" + string.Join(';', occurrences.Select(x => $"{x.Id}:{x.State}:{x.RunId}")) + "|" + string.Join(';', blockers)),
            schedules.Select(x => "pause:" + x.Id).ToArray(), occurrences.Select(x => "occurrence-history:" + x.Id).ToArray(), blockers);
    }
    public async Task QuiesceAsync(TestCompanyExecutionEnvelope envelope, Guid resetId, CancellationToken ct)
    {
        if (resetId == Guid.Empty) throw TestCompanyScheduleService.Invalid("schedule_reset_identity_required", "A stable reset identity is required.");
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            var ownsTransaction = db.Database.CurrentTransaction is null;
            if (ownsTransaction) db.ChangeTracker.Clear();
            await using var tx = ownsTransaction ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
            await TestCompanyScheduleLock.AcquireAsync(db, envelope.CompanyId, ct);
            await TestCompanyScheduleService.RequireOwnerAsync(db, envelope.CompanyId, envelope.ActorUserId, ct);
            var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == envelope.CompanyId, ct);
            var schedules = await db.TestCompanySchedules.IgnoreQueryFilters().Where(x => x.CompanyId == envelope.CompanyId && x.Generation == envelope.Generation).ToListAsync(ct);
            if (profile.ExecutionGeneration < envelope.Generation || profile.ExecutionGeneration != envelope.Generation && schedules.Any(x => x.QuiescedByResetId != resetId))
                throw TestCompanyScheduleService.Invalid("schedule_stale_generation", "An older generation must already have been quiesced by this reset before recovery.");
            if (schedules.Any(x => x.QuiescedByResetId is { } id && id != resetId)) throw TestCompanyScheduleService.Invalid("schedule_reset_conflict", "Recover the original reset identity.");
            foreach (var s in schedules.Where(x => x.QuiescedByResetId is null)) s.Quiesce(resetId, clock.GetUtcNow().UtcDateTime);
            foreach (var o in await db.TestCompanyScheduleOccurrences.IgnoreQueryFilters().Where(x => x.CompanyId == envelope.CompanyId && x.Generation == envelope.Generation && x.State == "reserved").ToListAsync(ct))
                o.Finish("cancelled", "reset_quiesced_before_dispatch", clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync(ct); if (tx is not null) await tx.CommitAsync(ct);
        });
    }
    // Activity restoration preserves all schedule/run history and deliberately never auto-starts generation.
    public async Task RestoreAsync(TestCompanyExecutionEnvelope envelope, Guid resetId, string stage, CancellationToken ct)
    {
        if (stage != "preserve_paused_activity") throw TestCompanyScheduleService.Invalid("schedule_reset_stage_unsupported", "Use the preserve_paused_activity stage.");
        await QuiesceAsync(envelope, resetId, ct);
        var preview = await PreviewAsync(envelope, ct);
        if (!preview.Supported) throw TestCompanyScheduleService.Invalid("schedule_drain_required", "Running or uncertain occurrences must drain or reconcile before restoration.");
    }
    public Task RecoverAsync(TestCompanyExecutionEnvelope envelope, Guid resetId, string stage, CancellationToken ct) => RestoreAsync(envelope, resetId, stage, ct);
}
