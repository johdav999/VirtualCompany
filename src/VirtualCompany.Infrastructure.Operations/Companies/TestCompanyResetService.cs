using System.Collections.Concurrent;
using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

public sealed class TestCompanyResetService(VirtualCompanyDbContext db, ICurrentUserCompanyService users,
    IEnumerable<ITestCompanyResetParticipant> registered, IAuditEventWriter audit, TimeProvider clock, ILogger<TestCompanyResetService> logger) : ITestCompanyResetService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Drivers = new();
    private readonly ITestCompanyResetParticipant[] participants = registered.OrderBy(x => x.Key, StringComparer.Ordinal).ToArray();
    // R2 history/bindings may be preserved by the central inventory, but only
    // their owning participant can decide whether their dependencies are safe.
    // Missing an integrated owner must never turn a blocked preview into a reset.
    private static readonly string[] Required = ["template_population", "test_company_schedules", "finance.synthetic-baseline",
        "operations.synthetic-documents", "mailbox.reset-isolation", "supplier-scenario-history", "finance.simulated-bank",
        "accounting-test-organisation", "finance.customer-receipts"];
    public async Task<TestCompanyResetPreviewDto> PreviewAsync(Guid companyId, CancellationToken ct)
    { var actor = await OwnerAsync(companyId, ct); return await BuildPreviewAsync(companyId, actor, ct); }
    public async Task<TestCompanyResetPreviewDto> SavePreviewAsync(Guid companyId, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear(); await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await GenerationLockAsync(companyId, ct); await OwnerAsync(companyId, ct);
            var p = await BuildPreviewAsync(companyId, actor, ct);
            var snapshot = JsonSerializer.SerializeToNode(p, Json)!;
            snapshot["preservedCompanySettings"] = JsonSerializer.SerializeToNode((await db.Companies.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == companyId, ct)).Settings, Json);
            var row = new TestCompanyResetPreview(companyId, actor, p.Fingerprint, snapshot.ToJsonString(), clock.GetUtcNow().UtcDateTime);
            db.TestCompanyResetPreviews.Add(row); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return p with { PreviewId = row.Id, ExpiresUtc = row.ExpiresUtc };
        });
    }
    private async Task<TestCompanyResetPreviewDto> BuildPreviewAsync(Guid companyId, Guid actor, CancellationToken ct)
    {
        var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == companyId, ct);
        var e = new TestCompanyExecutionEnvelope(companyId, profile.ExecutionGeneration, actor, "reset-preview");
        var previews = new List<TestCompanyResetParticipantPreview>();
        foreach (var participant in participants) previews.Add(await participant.PreviewAsync(e, ct));
        previews.Add(await new TestCompanyResetEligibility(db, participants).PreviewAsync(e, ct));
        var baseline = await db.TestCompanyRuns.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId &&
            x.ExecutionGeneration == profile.ExecutionGeneration && x.Kind == "population" && x.IsBaseline && x.Status == "completed", ct);
        var blockers = previews.SelectMany(x => x.Blockers).ToList();
        if (profile.ExecutionLifecycle != "active" || profile.ActiveResetId != null) blockers.Add("recover_existing_reset_or_fence");
        if (baseline is null) blockers.Add("completed_baseline_required");
        if (participants.Select(x => x.Key).Distinct().Count() != participants.Length || Required.Except(participants.Select(x => x.Key)).Any())
            blockers.Add("reset_participant_registration_incomplete");
        var fingerprint = TestCompanyPopulationTemplateV1.Hash("reset-preview-v1|" + companyId + "|" + actor + "|" + profile.ExecutionGeneration + "|" +
            baseline?.Id + "|" + baseline?.DefinitionHash + "|" + string.Join('|', previews.Select(x => x.Participant + ":" + x.Fingerprint + ":" + x.Supported)));
        return new(null, companyId, 1, profile.ExecutionGeneration, fingerprint, baseline?.Id, baseline?.TemplateVersion, baseline?.DefinitionHash,
            blockers.Count == 0, previews, blockers.Distinct().ToArray(), $"/api/test-companies/{companyId:D}/fresh-companies", null);
    }
    public async Task<TestCompanyResetProgressDto> ConfirmAsync(Guid companyId, ConfirmTestCompanyResetRequest request, CancellationToken ct)
    {
        try { return await ConfirmCoreAsync(companyId, request, ct); }
        catch (TestCompanyException ex)
        {
            db.ChangeTracker.Clear();
            await audit.WriteAsync(new(companyId, AuditActorTypes.User, (await users.GetCurrentUserAsync(CancellationToken.None))?.Id,
                "company.test_reset_denied", "company", companyId.ToString("D"), AuditEventOutcomes.Denied,
                "Reset confirmation was refused; save a supported current preview or use a fresh company.",
                Metadata: new Dictionary<string, string?> { ["reasonCode"] = ex.Code, ["previewId"] = request.PreviewId.ToString("D") }), CancellationToken.None);
            await db.SaveChangesAsync(CancellationToken.None); throw;
        }
    }
    private async Task<TestCompanyResetProgressDto> ConfirmCoreAsync(Guid companyId, ConfirmTestCompanyResetRequest request, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct);
        if (!request.ConfirmDestructive) throw Denied("reset_confirmation_required", "Explicit destructive confirmation of a saved current preview is required.");
        var id = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear(); await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await GenerationLockAsync(companyId, ct); await OwnerAsync(companyId, ct);
            var saved = await db.TestCompanyResetPreviews.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId &&
                x.Id == request.PreviewId && x.ActorUserId == actor, ct) ?? throw Denied("reset_preview_not_found", "Save a preview as this owner first.");
            if (saved.Fingerprint != request.Fingerprint) throw Denied("reset_preview_changed", "The confirmation fingerprint differs from the saved preview.");
            var existing = await db.TestCompanyResetOperations.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.PreviewId == saved.Id, ct);
            if (existing is not null) { await tx.CommitAsync(ct); return existing.Id; }
            if (saved.ExpiresUtc <= clock.GetUtcNow().UtcDateTime) throw Denied("reset_preview_expired", "Save a new preview before confirming.");
            var current = await BuildPreviewAsync(companyId, actor, ct);
            if (!current.Supported) throw Denied("reset_unsupported", "Preserve this company and use a fresh company/connection: " + string.Join(", ", current.Blockers));
            if (current.Fingerprint != saved.Fingerprint) throw Denied("reset_preview_changed", "Dependencies changed after preview. Save and confirm a new preview.");
            var row = new TestCompanyResetOperation(companyId, actor, saved.Id, current.SourceGeneration, current.BaselineRunId!.Value,
                current.TemplateVersion!, current.Fingerprint, saved.SnapshotJson, clock.GetUtcNow().UtcDateTime);
            db.TestCompanyResetOperations.Add(row);
            var run = new TestCompanyRun(row.Id, companyId, "reset", row.TemplateVersion, "reset:" + row.Id.ToString("N"),
                row.Fingerprint, saved.SnapshotJson, actor, false, (await db.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == companyId, ct)).Currency!);
            run.BindGeneration(row.TargetGeneration); run.PinDefinition(current.DefinitionHash!); run.SetStatus("running");
            var eligible = new TestCompanyRunStep(companyId, row.Id, "eligibility", 0); eligible.Complete(); run.Steps.Add(eligible);
            run.Steps.Add(new(companyId, row.Id, "remove_managed_data", 1));
            var restore = new TestCompanyRunStep(companyId, row.Id, "template_restore", 2);
            restore.Records.Add(new(companyId, row.Id, restore.Key, "population_run", row.BaselineRunId, "template_baseline")); run.Steps.Add(restore);
            db.TestCompanyRuns.Add(run);
            // Atomic compatibility mirror permits reset exclusion checks against an
            // older R1 schema without querying newly added profile columns.
            (await db.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == companyId, ct)).Settings.Extensions["test_company_reset_id"] = System.Text.Json.Nodes.JsonValue.Create(row.Id.ToString("D"));
            (await db.TestCompanyProfiles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == companyId, ct)).BeginReset(row.Id, row.SourceGeneration, clock.GetUtcNow().UtcDateTime);
            await AuditAsync(row, "company.test_reset_confirmed", "Owner confirmed the current supported preview; the source generation is fenced.", ct);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return row.Id;
        });
        return await RecoverAsync(companyId, id, ct);
    }
    public async Task<TestCompanyResetProgressDto> GetAsync(Guid companyId, Guid resetId, CancellationToken ct)
    { await OwnerAsync(companyId, ct); return Map(await LoadAsync(companyId, resetId, ct)); }
    public async Task<IReadOnlyList<TestCompanyResetProgressDto>> ListAsync(Guid companyId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        return (await db.TestCompanyResetOperations.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId)
            .OrderByDescending(x => x.CreatedUtc).Take(50).ToListAsync(ct)).Select(Map).ToArray();
    }
    public async Task<TestCompanyResetProgressDto> RecoverAsync(Guid companyId, Guid resetId, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct);
        var localDriver = Drivers.GetOrAdd(companyId, _ => new(1, 1)); await localDriver.WaitAsync(ct);
        var sessionLocked = false;
        try
        {
            if (db.Database.IsSqlServer())
            {
                await db.Database.OpenConnectionAsync(ct);
                await db.Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource={"test-company-reset-driver:" + companyId}, @LockMode='Exclusive', @LockOwner='Session', @LockTimeout=15000; IF @r<0 THROW 51000, 'Reset recovery is already running.', 1;", ct);
                sessionLocked = true;
            }
            using var grant = TestCompanyResetContext.Enter(resetId);
            for (var stage = 1; stage <= 6; stage++)
            {
                db.ChangeTracker.Clear(); var row = await LoadAsync(companyId, resetId, ct);
                if (row.ActorUserId != actor) throw new UnauthorizedAccessException("Recover using the initiating owner.");
                if (row.State == "completed") return Map(row);
                if (row.CompletedStages >= stage) continue;
                if (stage == 5)
                {
                    await ValidateGrantAsync(row, actor, ct);
                    await Participant("template_population").RecoverAsync(new(companyId, row.TargetGeneration, actor, "reset-restore:" + resetId, RunId: resetId), resetId, "template_restore", ct);
                }
                await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    db.ChangeTracker.Clear(); await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                    await GenerationLockAsync(companyId, ct);
                    row = await LoadAsync(companyId, resetId, ct); await ValidateGrantAsync(row, actor, ct);
                    if (row.CompletedStages >= stage) { await tx.CommitAsync(ct); return; }
                    var old = new TestCompanyExecutionEnvelope(companyId, row.SourceGeneration, actor, "reset:" + resetId, RunId: resetId);
                    var original = JsonSerializer.Deserialize<TestCompanyResetPreviewDto>(row.SnapshotJson, Json)!;
                    if (stage <= 3)
                    {
                        var coverage = await new TestCompanyResetEligibility(db, participants).PreviewAsync(old, ct);
                        if (!coverage.Supported) throw Denied("reset_dependency_changed", string.Join(", ", coverage.Blockers));
                        if (!original.Participants.Select(x => x.Participant).Order().SequenceEqual(participants.Select(x => x.Key).Append("operations.dependency-coverage").Order()))
                            throw Denied("reset_participants_changed", "Restore the participant registry used for this preview before recovery.");
                    }
                    switch (stage)
                    {
                        case 1:
                            foreach (var p in participants) await p.QuiesceAsync(old, resetId, ct);
                            if (participants.Any(x => x.Key == "finance.simulated-bank")) await Participant("finance.simulated-bank").RestoreAsync(old, resetId, "retire_simulated_bindings", ct);
                            foreach (var job in await db.CompanyOutboxMessages.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && x.ExecutionGeneration <= row.SourceGeneration &&
                                x.Status != CompanyOutboxMessageStatus.Dispatched && x.Status != CompanyOutboxMessageStatus.Failed).ToListAsync(ct))
                                job.MarkDiscarded("Retired by confirmed reset " + resetId + "; the old generation cannot execute.");
                            break;
                        case 2:
                            await RequireUnchangedParticipantAsync(original, old, "finance.synthetic-baseline", ct);
                            await RequireUnchangedParticipantAsync(original, old, "operations.synthetic-documents", ct);
                            await Participant("finance.synthetic-baseline").RestoreAsync(old, resetId, "remove_synthetic_baseline", ct);
                            break;
                        case 3:
                            await RequireUnchangedParticipantAsync(original, old, "operations.synthetic-documents", ct);
                            await Participant("operations.synthetic-documents").RestoreAsync(old, resetId, "retire_synthetic_documents", ct);
                            (await db.TestCompanyRunSteps.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == companyId && x.RunId == resetId && x.Key == "remove_managed_data", ct)).Complete();
                            break;
                        case 4:
                            (await db.TestCompanyProfiles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == companyId, ct)).AdvanceReset(resetId, row.SourceGeneration);
                            break;
                        case 5:
                            if (!await db.TestCompanyRuns.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.ExecutionGeneration == row.TargetGeneration && x.Kind == "population" &&
                                x.IdempotencyKey == "reset-populate:" + resetId.ToString("N") && x.Status == "completed", ct))
                                throw Denied("reset_population_incomplete", "Recover the retained restoration run before releasing the reset.");
                            (await db.TestCompanyRunSteps.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == companyId && x.RunId == resetId && x.Key == "template_restore", ct)).Complete();
                            break;
                        case 6:
                            if (await db.TestCompanyExecutionAttempts.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.State != "completed", ct))
                                throw Denied("reset_drain_required", "Restoration execution must finish before releasing the reset.");
                            (await db.TestCompanyProfiles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == companyId, ct)).CompleteReset(resetId, row.TargetGeneration);
                            (await db.TestCompanyRuns.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == companyId && x.Id == resetId, ct)).SetStatus("completed");
                            var company = await db.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == companyId, ct);
                            company.UpdateBrandingAndSettings(company.Branding, System.Text.Json.Nodes.JsonNode.Parse(row.SnapshotJson)!["preservedCompanySettings"]!.Deserialize<CompanySettings>(Json)!);
                            break;
                    }
                    row.Checkpoint(stage); if (stage == 6) row.Complete(clock.GetUtcNow().UtcDateTime);
                    await AuditAsync(row, "company.test_reset_stage_completed", "Committed reset stage " + stage + "; schedules stay paused and old mailbox reads stay retired.", ct);
                    await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
                });
            }
            return Map(await LoadAsync(companyId, resetId, ct));
        }
        catch (Exception ex) when (ex is not UnauthorizedAccessException)
        {
            logger.LogError(ex, "Test company reset {ResetId} for {CompanyId} interrupted; the owning fence is retained.", resetId, companyId);
            db.ChangeTracker.Clear();
            var row = await db.TestCompanyResetOperations.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == resetId, CancellationToken.None);
            if (row is not null && row.State != "completed")
            {
                row.Interrupted(ex is TestCompanyException known ? known.Code : "reset_interrupted", "Reset remains fenced. Recover this same reset as its initiating owner; completed stages and prior history are retained.");
                await AuditAsync(row, "company.test_reset_interrupted", row.FailureMessage!, CancellationToken.None);
                await db.SaveChangesAsync(CancellationToken.None);
                return Map(row);
            }
            throw;
        }
        finally
        {
            if (sessionLocked)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"EXEC sys.sp_releaseapplock @Resource={"test-company-reset-driver:" + companyId}, @LockOwner='Session';", CancellationToken.None);
                await db.Database.CloseConnectionAsync();
            }
            localDriver.Release();
        }
    }
    private async Task RequireUnchangedParticipantAsync(TestCompanyResetPreviewDto original, TestCompanyExecutionEnvelope e, string key, CancellationToken ct)
    {
        var actual = await Participant(key).PreviewAsync(e, ct);
        if (!actual.Supported || actual.Fingerprint != original.Participants.Single(x => x.Participant == key).Fingerprint)
            throw Denied("reset_dependency_changed", "Managed dependencies changed before removal: " + key + ". Preserve the fence and investigate.");
    }
    private async Task ValidateGrantAsync(TestCompanyResetOperation row, Guid actor, CancellationToken ct)
    {
        await OwnerAsync(row.CompanyId, ct);
        var p = await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == row.CompanyId, ct);
        if (row.ActorUserId != actor || p.ActiveResetId != row.Id || p.ExecutionGeneration != (row.CompletedStages < 4 ? row.SourceGeneration : row.TargetGeneration) ||
            p.ExecutionLifecycle != (row.CompletedStages < 4 ? "fenced" : "restoring"))
            throw Denied("reset_fence_changed", "This operation no longer owns the expected generation/fence.");
    }
    private async Task<Guid> OwnerAsync(Guid company, CancellationToken ct)
    {
        var user = await users.GetCurrentUserAsync(ct) ?? throw new UnauthorizedAccessException();
        if (!await db.CompanyMemberships.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == company && x.UserId == user.Id && x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct))
            throw new UnauthorizedAccessException();
        if (!await db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == company && x.IsTestCompany && !x.IsDemoTenant, ct) ||
            !await db.TestCompanyProfiles.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == company, ct))
            throw Denied("reset_requires_test_company", "Only a persistent test company supports reset. Preserve ordinary and legacy demo companies.");
        return user.Id;
    }
    private async Task<TestCompanyResetOperation> LoadAsync(Guid company, Guid id, CancellationToken ct) => await db.TestCompanyResetOperations.IgnoreQueryFilters()
        .SingleOrDefaultAsync(x => x.CompanyId == company && x.Id == id, ct) ?? throw Denied("reset_not_found", "Reset was not found in this company.");
    private ITestCompanyResetParticipant Participant(string key) => participants.Single(x => x.Key == key);
    private Task AuditAsync(TestCompanyResetOperation r, string action, string message, CancellationToken ct) => audit.WriteAsync(new(r.CompanyId, AuditActorTypes.User,
        r.ActorUserId, action, "test_company_reset", r.Id.ToString("D"), AuditEventOutcomes.Succeeded, message,
        Metadata: new Dictionary<string, string?> { ["resetId"] = r.Id.ToString("D"), ["sourceGeneration"] = r.SourceGeneration.ToString(), ["stage"] = r.CompletedStages.ToString(), ["previewFingerprint"] = r.Fingerprint }), ct);
    private static TestCompanyResetProgressDto Map(TestCompanyResetOperation r) => new(r.Id, r.CompanyId, r.ActorUserId, r.SourceGeneration, r.TargetGeneration,
        r.State, r.CompletedStages, r.FailureCode, r.FailureMessage, r.BaselineRunId, r.TemplateVersion, r.Fingerprint, r.CreatedUtc, r.CompletedUtc);
    private static TestCompanyException Denied(string code, string message) => new(code, message);
    private Task GenerationLockAsync(Guid company, CancellationToken ct) => !db.Database.IsSqlServer() ? Task.CompletedTask :
        db.Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource={"test-company-generation:" + company.ToString("D")}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000; IF @r < 0 THROW 51000, 'Reset execution boundary is busy.', 1;", ct);
}
