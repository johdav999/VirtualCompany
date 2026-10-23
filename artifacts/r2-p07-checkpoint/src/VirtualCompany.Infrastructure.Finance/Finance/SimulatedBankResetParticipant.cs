using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Finance;

// Adapter history is retired, never erased. Native imported/posted dependencies require their owning participant.
public sealed class SimulatedBankResetParticipant(VirtualCompanyDbContext db, TimeProvider clock, IAuditEventWriter audit) : ITestCompanyResetParticipant, ITestCompanyResetScopeContributor
{
    public string Key => "finance.simulated-bank";
    public IReadOnlyCollection<Type> CoveredEntityTypes => [typeof(SimulatedBankBinding), typeof(SimulatedBankTransaction), typeof(SimulatedBankPayment), typeof(BankConnection), typeof(CompanyBankAccount), typeof(BankAccountMapping)];
    public async Task<TestCompanyResetParticipantPreview> PreviewAsync(TestCompanyExecutionEnvelope e, CancellationToken ct)
    {
        await AuthorizeAsync(e, false, ct);
        var bindings = await db.Set<SimulatedBankBinding>().IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == e.CompanyId && x.Generation == e.Generation).OrderBy(x => x.Id).ToListAsync(ct);
        var ids = bindings.Select(x => x.Id).ToArray();
        var blockers = new List<string>();
        var allBindings = await db.Set<SimulatedBankBinding>().IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == e.CompanyId).ToListAsync(ct);
        var allIds = allBindings.Select(x => x.Id).ToArray(); var accountIds = allBindings.Select(x => x.AccountId).ToArray();
        var connections = await db.BankConnections.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == e.CompanyId).ToListAsync(ct);
        var accounts = await db.CompanyBankAccounts.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == e.CompanyId).ToListAsync(ct);
        var mappings = await db.BankAccountMappings.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == e.CompanyId).ToListAsync(ct);
        if (connections.Any(x => !allIds.Contains(x.Id) || x.ProviderKey != SimulatedBankBindingGuard.ProviderKey) ||
            accounts.Any(x => !accountIds.Contains(x.Id)) || mappings.Any(x => !accountIds.Contains(x.CompanyBankAccountId)))
            blockers.Add("unowned_or_live_bank_configuration");
        if (await db.PaymentBatchExecutions.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == e.CompanyId && ids.Contains(x.BankConnectionId), ct)) blockers.Add("native_payment_execution_requires_finance_reset_scope");
        if (await db.BankFeedSourceTransactions.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == e.CompanyId && db.BankFeedCheckpoints.IgnoreQueryFilters().Any(c => c.CompanyId == e.CompanyId && c.Id == x.CheckpointId && ids.Contains(c.ConnectionId)), ct)) blockers.Add("imported_bank_rows_and_postings_require_finance_reset_scope");
        if (await db.BankFeedCheckpoints.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == e.CompanyId && ids.Contains(x.ConnectionId) && x.Status == "running", ct)) blockers.Add("bank_feed_lease_active");
        var inputs = await db.Set<SimulatedBankTransaction>().IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == e.CompanyId && ids.Contains(x.BindingId)).OrderBy(x => x.Id).Select(x => x.Fingerprint).ToListAsync(ct);
        return new(Key, blockers.Count == 0, SimulatedBankBindingGuard.Hash(string.Join("|", bindings.Select(x => $"{x.Id}:{x.Fingerprint}:{x.RevokedUtc:O}:{x.ResetId}").Concat(inputs)) +
            TestCompanyResetInventory.Snapshot(db, typeof(BankConnection), connections) + TestCompanyResetInventory.Snapshot(db, typeof(CompanyBankAccount), accounts) + TestCompanyResetInventory.Snapshot(db, typeof(BankAccountMapping), mappings)),
            bindings.Select(x => $"retire_simulated_binding:{x.Id}").ToArray(), ["simulated_input_history", "native_connections", "audit_history"], blockers);
    }
    public async Task QuiesceAsync(TestCompanyExecutionEnvelope e, Guid resetId, CancellationToken ct)
    {
        await AuthorizeAsync(e, true, ct);
        var preview = await PreviewAsync(e, ct);
        if (!preview.Supported) throw SimulatedBankBindingGuard.Denied(string.Join(", ", preview.Blockers));
        if (resetId == Guid.Empty) throw SimulatedBankBindingGuard.Denied("A persisted reset identity is required.");
    }
    public async Task RestoreAsync(TestCompanyExecutionEnvelope e, Guid resetId, string stage, CancellationToken ct)
    {
        if (stage != "retire_simulated_bindings") throw SimulatedBankBindingGuard.Denied("The simulated adapter supports only retire_simulated_bindings.");
        await SimulatedBankService.MutateAsync(db, e.CompanyId, async () => {
            await QuiesceAsync(e, resetId, ct);
            if (await db.TestCompanyExecutionAttempts.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == e.CompanyId && x.Generation == e.Generation && (x.State == "started" || x.State == "reconciliation_required"), ct))
                throw SimulatedBankBindingGuard.Denied("Drain and reconcile generation leases before retiring the adapter.");
            var rows = db.Set<SimulatedBankBinding>().IgnoreQueryFilters().Where(x => x.CompanyId == e.CompanyId && x.Generation == e.Generation);
            if (await rows.AnyAsync(x => x.ResetId != null && x.ResetId != resetId, ct)) throw SimulatedBankBindingGuard.Denied("Another reset owns this adapter history.");
            // Narrow fenced mutation: checked under the same SQL generation lock; business saves remain blocked.
            var changed = await rows.Where(x => x.ResetId == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedUtc, clock.GetUtcNow().UtcDateTime).SetProperty(x => x.ResetId, resetId), ct);
            if (changed > 0) {
                await audit.WriteAsync(new(e.CompanyId, AuditActorTypes.User, e.ActorUserId, "company.simulated_bank_retired", "company", e.CompanyId.ToString("D"),
                    AuditEventOutcomes.Succeeded, "Fenced simulated bindings retired; inputs, native records and audit remain preserved.",
                    Metadata: new Dictionary<string, string?> { ["resetId"] = resetId.ToString("D"), ["generation"] = e.Generation.ToString(), ["mode"] = "simulated" }), ct);
                await db.SaveChangesAsync(ct);
            }
            return true;
        }, ct);
    }
    public Task RecoverAsync(TestCompanyExecutionEnvelope e, Guid resetId, string stage, CancellationToken ct) => RestoreAsync(e, resetId, stage, ct);
    private async Task AuthorizeAsync(TestCompanyExecutionEnvelope e, bool fenced, CancellationToken ct)
    {
        if (!await db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == e.CompanyId && x.IsTestCompany && !x.IsDemoTenant, ct) ||
            !await db.CompanyMemberships.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == e.CompanyId && x.UserId == e.ActorUserId && x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct) ||
            !await db.TestCompanyProfiles.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == e.CompanyId && x.ExecutionGeneration == e.Generation && (!fenced || x.ExecutionLifecycle == "fenced"), ct))
            throw SimulatedBankBindingGuard.Denied("The owning reset must authorize this exact company/generation and fence it before mutation.");
    }
}
