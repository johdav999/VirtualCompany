using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Persistence;

public sealed partial class VirtualCompanyDbContext
{
    private TestCompanyExecutionEnvelope? _pendingFixtureExecution;
    // Fixture builders deliberately leave commit ownership with their caller. Retain
    // the admitted generation until that context commits, even after the async scope exits.
    public void RetainTestCompanyFixtureExecution(TestCompanyExecutionEnvelope envelope)
    {
        if (_pendingFixtureExecution is { } prior && (prior.CompanyId != envelope.CompanyId || prior.Generation != envelope.Generation))
            throw new TestCompanyException("test_company_execution_context_changed", "Use a separate context for another fixture generation.");
        _pendingFixtureExecution = envelope;
    }
    private Task<int> SaveGenerationProtectedAsync(Func<Task<int>> save, CancellationToken ct) =>
        Database.CurrentTransaction is null && Database.IsRelational()
            ? Database.CreateExecutionStrategy().ExecuteAsync(() => SaveGenerationProtectedCoreAsync(save, ct))
            : SaveGenerationProtectedCoreAsync(save, ct);

    private async Task<int> SaveGenerationProtectedCoreAsync(Func<Task<int>> save, CancellationToken ct)
    {
        var envelope = TestCompanyExecutionContext.Current ?? _pendingFixtureExecution;
        // Ordinary/manual mutations also participate in the reset lock. Without this,
        // a non-generator writer could add an unknown dependency after confirmation.
        var changedCompanies = ChangeTracker.Entries().Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted &&
            x.Entity is ICompanyOwnedEntity && x.Entity is not (AuditEvent or TestCompanyExecutionAttempt or TestCompanyResetOperation or TestCompanyResetPreview) &&
            !(x.Entity is CompanyOutboxMessage && x.State == EntityState.Modified))
            .Select(x => ((ICompanyOwnedEntity)x.Entity).CompanyId)
            .Concat(ChangeTracker.Entries<Company>().Where(x => x.State == EntityState.Modified).Select(x => x.Entity.Id)).Distinct().Order().ToArray();
        var ownResetTransaction = Database.CurrentTransaction is null && Database.IsRelational() && changedCompanies.Length > 0;
        await using var resetTransaction = ownResetTransaction ? await Database.BeginTransactionAsync(ct) : null;
        foreach (var company in changedCompanies)
        {
            if (Database.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer")
                await Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource={"test-company-generation:" + company.ToString("D")}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000; IF @r < 0 THROW 51000, 'Test company execution boundary is busy.', 1;", ct);
            var settings = await Companies.IgnoreQueryFilters().AsNoTracking().Where(x => x.Id == company).Select(x => x.Settings).SingleOrDefaultAsync(ct);
            if (Guid.TryParse(settings?.Extensions.TryGetValue("test_company_reset_id", out var resetNode) == true ? resetNode?.ToString() : null, out var reset) && TestCompanyResetContext.Current != reset)
                throw new TestCompanyException("test_company_reset_in_progress", "Business changes are paused. Recover the owning reset before continuing.");
            await ProtectRetiredMailboxIdentitiesAsync(company, ct);
        }
        async Task<int> CommitAsync() { var value = await save(); if (resetTransaction is not null) await resetTransaction.CommitAsync(ct); return value; }
        if (envelope is null) return await CommitAsync();
        var businessMutation = ChangeTracker.Entries().Any(x => x.Entity is ICompanyOwnedEntity owned && owned.CompanyId == envelope.CompanyId &&
            x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted &&
            x.Entity is not TestCompanyExecutionAttempt && x.Entity is not AuditEvent &&
            !(x.Entity is CompanyOutboxMessage && x.State == EntityState.Modified) &&
            !(x.Entity is TestCompanyRun or TestCompanyRunStep && x.State == EntityState.Modified));
        if (!businessMutation) return await CommitAsync();
        // Use the same transaction lock as admission/fencing. A fence cannot pass the
        // final generation check and then overtake this commit on SQL Server.
        var ownTransaction = Database.CurrentTransaction is null && Database.IsRelational();
        await using var transaction = ownTransaction ? await Database.BeginTransactionAsync(ct) : null;
        if (Database.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer")
            await Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource={"test-company-generation:" + envelope.CompanyId.ToString("D")}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000; IF @r < 0 THROW 51000, 'Test company execution boundary is busy.', 1;", ct);
        var profile = await TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == envelope.CompanyId, ct);
        if (profile is not null && (profile.ExecutionGeneration != envelope.Generation ||
            profile.ExecutionLifecycle != "active" && !(profile.ExecutionLifecycle == "restoring" && profile.ActiveResetId == TestCompanyResetContext.Current)))
            throw new TestCompanyException(profile.ExecutionGeneration != envelope.Generation ? "test_company_stale_generation" : "test_company_generation_fenced",
                "The test company generation was fenced before this business mutation could commit.");
        if (TestCompanyExecutionContext.Lease is { } lease && !await TestCompanyExecutionAttempts.IgnoreQueryFilters().AnyAsync(x =>
            x.CompanyId == envelope.CompanyId && x.Id == lease.Id && x.OwnerToken == lease.Owner && x.State == "started" && x.ExpiresUtc > _supportClock.GetUtcNow().UtcDateTime, ct))
            throw new TestCompanyException("test_company_execution_lease_expired", "This worker no longer owns an active execution lease. Recover the durable operation in a fresh scope.");
        if (profile is not null && envelope.ActorUserId != Guid.Empty && !await CompanyMemberships.IgnoreQueryFilters().AnyAsync(x =>
            x.CompanyId == envelope.CompanyId && x.UserId == envelope.ActorUserId && x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct))
            throw new TestCompanyException("test_company_execution_owner_removed", "The initiating owner no longer has permission to commit test company work.");
        foreach (var run in ChangeTracker.Entries<TestCompanyRun>().Where(x => x.State == EntityState.Added && x.Entity.CompanyId == envelope.CompanyId))
            run.Entity.BindGeneration(envelope.Generation);
        var result = await CommitAsync();
        if (transaction is not null) await transaction.CommitAsync(ct);
        return result;
    }
}
