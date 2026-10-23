using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Tenancy;

/// <summary>Durable admission and drain accounting, independent of the caller's transaction.</summary>
public sealed class TestCompanyExecutionBoundary(IServiceScopeFactory scopes, TimeProvider clock) : ITestCompanyExecutionBoundary
{
    public async Task ExecuteAsync(TestCompanyExecutionEnvelope envelope, string kind, Func<CancellationToken, Task> action, CancellationToken ct)
        => await ExecuteAsync(envelope, kind, async token => { await action(token); return true; }, ct);

    public async Task<T> ExecuteAsync<T>(TestCompanyExecutionEnvelope envelope, string kind, Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        var parent = TestCompanyExecutionContext.Current;
        if (parent?.CompanyId == envelope.CompanyId && envelope.ActorUserId == Guid.Empty)
            envelope = envelope with { ActorUserId = parent.ActorUserId };
        if (parent?.CompanyId == envelope.CompanyId && parent.Generation != envelope.Generation)
        {
            await DenialAsync(envelope.CompanyId, "test_company_stale_generation", ct);
            throw Denied("test_company_stale_generation");
        }
        if (parent?.CompanyId == envelope.CompanyId && kind != "send")
        {
            using var nested = TestCompanyExecutionContext.Enter(envelope, TestCompanyExecutionContext.Lease);
            await CheckAsync(envelope.CompanyId, envelope.Generation, ct);
            return await action(ct);
        }
        // Reservation commits before any business transaction or provider invocation.
        var attempt = await ReserveAsync(envelope, kind, ct);
        if (attempt is null) return await action(ct); // Ordinary companies keep their existing behavior.
        using var ambient = TestCompanyExecutionContext.Enter(envelope, (attempt.Id, attempt.OwnerToken));
        var invoked = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            await CheckAsync(envelope.CompanyId, envelope.Generation, ct);
            invoked = true;
            var result = await action(ct);
            var ambiguous = result is MailboxSubmissionResult submission && submission.Outcome == MailboxSubmissionOutcome.Ambiguous;
            var accepted = kind == "send" && (result is not MailboxSubmissionResult response || response.Outcome == MailboxSubmissionOutcome.Accepted);
            await FinishAsync(attempt, ambiguous, ambiguous ? "test_company_provider_outcome_unknown" : accepted ? "test_company_submission_accepted" : null);
            return result;
        }
        catch (Exception ex)
        {
            // A failed persistence acknowledgement or cancelled provider request may follow
            // successful submission. Never turn elapsed time or cancellation into permission to resend.
            var policyDenial = ex is TestCompanyException or UnauthorizedAccessException ||
                ex is MailboxProviderExecutionException mailbox && (mailbox.Code.StartsWith("test_company_", StringComparison.Ordinal) || mailbox.Code == "mailbox_invalid_header");
            await FinishAsync(attempt, kind == "send" && invoked && !policyDenial, ex is TestCompanyException known ? known.Code : "test_company_execution_interrupted");
            throw;
        }
    }

    public async Task CheckAsync(Guid companyId, long generation, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var code = await ReasonAsync(db, companyId, generation, ct);
        if (code is null && TestCompanyExecutionContext.Current is { } current && current.CompanyId == companyId && current.ActorUserId != Guid.Empty &&
            !await IsOwnerAsync(db, companyId, current.ActorUserId, ct)) code = "test_company_execution_owner_removed";
        if (code is null && TestCompanyExecutionContext.Current?.CompanyId == companyId && TestCompanyExecutionContext.Lease is { } lease &&
            !await db.TestCompanyExecutionAttempts.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.Id == lease.Id &&
                x.OwnerToken == lease.Owner && x.State == "started" && x.ExpiresUtc > clock.GetUtcNow().UtcDateTime, ct))
            code = "test_company_execution_lease_expired";
        if (code is null) return;
        await DenialAsync(companyId, code, ct);
        throw Denied(code);
    }

    public async Task ConfirmSubmissionAsync(Guid companyId, long generation, string businessKey, string providerReference, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(providerReference)) throw new ArgumentException("Positive provider evidence is required.");
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
            await LockAsync(db, companyId, ct);
            var rows = await db.TestCompanyExecutionAttempts.IgnoreQueryFilters().Where(x => x.CompanyId == companyId &&
                x.Generation == generation && x.BusinessKey == businessKey && x.Kind == "send" && x.State != "completed").ToListAsync(ct);
            if (rows.Count == 0) return;
            foreach (var row in rows) row.ConfirmSubmission(clock.GetUtcNow().UtcDateTime);
            await scope.ServiceProvider.GetRequiredService<IAuditEventWriter>().WriteAsync(new(companyId, AuditActorTypes.System, null,
                "company.test_submission_reconciled", "company", companyId.ToString("D"), AuditEventOutcomes.Succeeded,
                "The owning mailbox adapter positively found the retained message; the execution reservation is reconciled.",
                Metadata: new Dictionary<string, string?> { ["generation"] = generation.ToString(), ["businessKey"] = businessKey,
                    ["providerEvidenceHash"] = TestCompanyPopulationTemplateV1.Hash(providerReference) }), ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        });
    }

    private async Task<TestCompanyExecutionAttempt?> ReserveAsync(TestCompanyExecutionEnvelope envelope, string kind, CancellationToken ct, int contentionAttempt = 0)
    {
        if (kind is not ("generation" or "send" or "inbox" or "workflow")) throw new ArgumentException("Unknown execution kind.", nameof(kind));
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        if (!await db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == envelope.CompanyId && x.IsTestCompany, ct)) return null;
        var result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await LockAsync(db, envelope.CompanyId, ct);
            var code = await ReasonAsync(db, envelope.CompanyId, envelope.Generation, ct);
            if (code is null && envelope.ActorUserId != Guid.Empty && !await IsOwnerAsync(db, envelope.CompanyId, envelope.ActorUserId, ct))
                code = "test_company_execution_owner_removed";
            if (code is null && kind == "send" && await db.TestCompanyExecutionAttempts.IgnoreQueryFilters().AnyAsync(x =>
                x.CompanyId == envelope.CompanyId && x.Generation == envelope.Generation && x.BusinessKey == envelope.BusinessKey &&
                (x.ReasonCode == "test_company_submission_accepted" || x.ReasonCode == "test_company_submission_confirmed"), ct))
                code = "test_company_submission_already_confirmed";
            if (code is null)
            {
                var pending = await db.TestCompanyExecutionAttempts.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.CompanyId == envelope.CompanyId &&
                    x.Generation == envelope.Generation && x.BusinessKey == envelope.BusinessKey && x.State != "completed", ct);
                if (pending is not null)
                {
                    if (pending.Kind != "send" && pending.State == "started" && pending.ExpiresUtc <= clock.GetUtcNow().UtcDateTime)
                        pending.Finish(pending.OwnerToken, false, "test_company_expired_internal_lease_revoked", clock.GetUtcNow().UtcDateTime);
                    else code = pending.State == "started" && pending.ExpiresUtc > clock.GetUtcNow().UtcDateTime
                        ? "test_company_execution_busy" : "test_company_execution_unresolved";
                }
            }
            if (code is not null) return (Attempt: (TestCompanyExecutionAttempt?)null, Code: code);
            var attempt = new TestCompanyExecutionAttempt(envelope.CompanyId, envelope.Generation, envelope.BusinessKey, kind, Guid.NewGuid(), clock.GetUtcNow().UtcDateTime);
            db.TestCompanyExecutionAttempts.Add(attempt);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return (Attempt: (TestCompanyExecutionAttempt?)attempt, Code: (string?)null);
        });
        if (result.Code is not null)
        {
            if (result.Code == "test_company_execution_busy" && contentionAttempt < 150)
            {
                await Task.Delay(100, ct);
                return await ReserveAsync(envelope, kind, ct, contentionAttempt + 1);
            }
            await DenialAsync(envelope.CompanyId, result.Code, ct);
            throw Denied(result.Code);
        }
        return result.Attempt;
    }

    private async Task FinishAsync(TestCompanyExecutionAttempt attempt, bool ambiguous, string? code)
    {
        // A cancelled caller must not cancel durable outcome recording.
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, CancellationToken.None);
            await LockAsync(db, attempt.CompanyId, CancellationToken.None);
            var row = await db.TestCompanyExecutionAttempts.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == attempt.CompanyId && x.Id == attempt.Id);
            if (row.State != "started") return;
            row.Finish(attempt.OwnerToken, ambiguous, code, clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync();
            await transaction.CommitAsync(CancellationToken.None);
        });
    }

    public async Task FenceAsync(Guid companyId, long generation, Guid actorUserId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        // Internal contract for P08; there is deliberately no HTTP fence/reset endpoint.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await LockAsync(db, companyId, ct);
            if (!await IsOwnerAsync(db, companyId, actorUserId, ct)) throw new UnauthorizedAccessException();
            var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == companyId, ct);
            profile.Fence(generation, clock.GetUtcNow().UtcDateTime);
            // A repeat fence can drain abandoned internal workers. Their tokens are
            // revoked atomically, so any late business commit/provider check fails.
            // Separately reserved sends and legacy submission checkpoints remain blockers.
            var expired = await db.TestCompanyExecutionAttempts.IgnoreQueryFilters().Where(x => x.CompanyId == companyId &&
                x.Generation == generation && x.Kind != "send" && x.State == "started" && x.ExpiresUtc <= clock.GetUtcNow().UtcDateTime).ToListAsync(ct);
            foreach (var row in expired) row.Finish(row.OwnerToken, false, "test_company_fenced_expired_internal_lease", clock.GetUtcNow().UtcDateTime);
            await scope.ServiceProvider.GetRequiredService<IAuditEventWriter>().WriteAsync(new(companyId, AuditActorTypes.User, actorUserId,
                "company.test_execution_fenced", "company", companyId.ToString("D"), AuditEventOutcomes.Succeeded,
                "New execution is fenced. Active and unresolved attempts must be drained or reconciled before restoration.",
                Metadata: new Dictionary<string, string?> { ["expiredInternalLeasesRevoked"] = expired.Count.ToString() }), ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        });
    }

    public async Task<TestCompanyExecutionDiagnosticsDto> GetAsync(Guid companyId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var user = await scope.ServiceProvider.GetRequiredService<ICurrentUserCompanyService>().GetCurrentUserAsync(ct);
        if (user is null || !await IsOwnerAsync(db, companyId, user.Id, ct)) throw new UnauthorizedAccessException();
        var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId, ct)
            ?? throw Denied("test_company_profile_missing");
        var attempts = await db.TestCompanyExecutionAttempts.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.State != "completed").OrderBy(x => x.StartedUtc)
            .Select(x => new TestCompanyExecutionAttemptDto(x.Id, x.Generation, x.BusinessKey, x.Kind, x.State, x.ExpiresUtc, x.ReasonCode)).ToListAsync(ct);
        // Legacy R1 reservations predate the lease table. They remain restoration blockers.
        var legacySteps = await db.TestCompanyRunSteps.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.Status == "ambiguous").ToListAsync(ct);
        attempts.AddRange(legacySteps.Select(x => new TestCompanyExecutionAttemptDto(x.RunId, 0, "legacy-supplier:" + x.RunId + ":" + x.Key,
            "send", "reconciliation_required", x.StartedUtc ?? DateTime.MinValue, "test_company_legacy_submission_unresolved")));
        var legacyDeliveries = await db.CustomerInvoiceEmailDeliveries.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && (x.Status == CustomerInvoiceDeliveryStatuses.Sending || x.Status == CustomerInvoiceDeliveryStatuses.ReconciliationRequired)).ToListAsync(ct);
        attempts.AddRange(legacyDeliveries.Select(x => new TestCompanyExecutionAttemptDto(x.Id, 0, "legacy-invoice:" + x.Id,
            "send", "reconciliation_required", x.UpdatedUtc, "test_company_legacy_submission_unresolved")));
        return new(companyId, profile.ExecutionGeneration, profile.ExecutionLifecycle, profile.ExecutionLifecycle != "fenced" || attempts.Count != 0, attempts,
            scope.ServiceProvider.GetServices<ITestCompanyScenarioDescriptor>().Select(x => x.Capability).ToArray());
    }

    private async Task DenialAsync(Guid companyId, string code, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        if (!await db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId, ct)) return;
        await scope.ServiceProvider.GetRequiredService<IAuditEventWriter>().WriteAsync(new(companyId, AuditActorTypes.System, null,
            "company.test_execution_denied", "company", companyId.ToString("D"), AuditEventOutcomes.Denied,
            "Execution refused; inspect the company generation and unresolved attempts.", Metadata: new Dictionary<string, string?> { ["reasonCode"] = code }), ct);
        await db.SaveChangesAsync(ct);
    }

    private static async Task<string?> ReasonAsync(VirtualCompanyDbContext db, Guid companyId, long generation, CancellationToken ct)
    {
        var company = await db.Companies.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.Id == companyId, ct);
        if (company is null) return "test_company_execution_company_missing";
        if (!company.IsTestCompany) return null;
        var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId, ct);
        if (profile is null) return "test_company_profile_missing";
        if (generation != profile.ExecutionGeneration) return "test_company_stale_generation";
        return profile.ExecutionLifecycle == "active" && profile.ActiveResetId is null ||
            profile.ExecutionLifecycle == "restoring" && profile.ActiveResetId is { } reset && TestCompanyResetContext.Current == reset
            ? null : "test_company_generation_fenced";
    }

    private static Task<bool> IsOwnerAsync(VirtualCompanyDbContext db, Guid companyId, Guid actor, CancellationToken ct) =>
        db.CompanyMemberships.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.UserId == actor &&
            x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct);

    internal static Task LockAsync(VirtualCompanyDbContext db, Guid companyId, CancellationToken ct) => !db.Database.IsSqlServer() ? Task.CompletedTask :
        db.Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource={"test-company-generation:" + companyId.ToString("D")}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000; IF @r < 0 THROW 51000, 'Test company execution boundary is busy.', 1;", ct);

    private static TestCompanyException Denied(string code) => new(code,
        "Test company execution is unavailable. Inspect its current generation, fence and unresolved execution attempts before retrying.");
}
