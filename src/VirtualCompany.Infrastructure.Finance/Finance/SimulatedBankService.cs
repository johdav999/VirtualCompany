using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class SimulatedBankService(VirtualCompanyDbContext db, ICurrentUserCompanyService users,
    ITestCompanyExecutionBoundary boundary, SimulatedBankBindingGuard guard,
    IProtectedBankCredentialStore credentials, TimeProvider clock) : ITestCompanyBankService
{
    public async Task<SimulatedBankSetupDto> GetAsync(Guid companyId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        var bindings = await db.Set<SimulatedBankBinding>().IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId).OrderByDescending(x => x.CreatedUtc).ToListAsync(ct);
        var results = new List<SimulatedBankBindingDto>();
        foreach (var binding in bindings) {
            var dto = Map(binding);
            try { await guard.RequireAsync(companyId, binding.Id, ct, checkExecution: false); }
            catch (TestCompanyException ex) { dto = dto with { Available = false, ReasonCode = ex.Code }; }
            results.Add(dto);
        }
        return new(results);
    }
    public async Task<SimulatedBankBindingDto> ConfigureAsync(Guid companyId, ConfigureSimulatedBankRequest r, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct);
        if (r.PaymentOutcome is not ("completed" or "rejected" or "temporary_failure" or "ambiguous") || r.AccountId == Guid.Empty || r.Generation < 0)
            throw SimulatedBankBindingGuard.Denied("Choose a supported simulated outcome and company account.");
        return await boundary.ExecuteAsync(new(companyId, r.Generation, actor, $"simulated-configure:{r.AccountId:N}"), "generation", token =>
            MutateAsync(db, companyId, async () => {
                await OwnerAsync(companyId, token);
                var account = await db.CompanyBankAccounts.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == r.AccountId && x.IsActive, token)
                    ?? throw SimulatedBankBindingGuard.Denied("Choose an active account belonging to this company.");
                if (account.Currency != r.Currency) throw SimulatedBankBindingGuard.Denied("Use the selected account currency exactly.");
                var id = SimulatedBankBindingGuard.Identity($"simulated:{companyId:N}:{r.Generation}:{account.Id:N}");
                var fingerprint = SimulatedBankBindingGuard.Hash(JsonSerializer.Serialize(new { companyId, r.AccountId, r.Generation, r.Currency, r.PaymentOutcome, Provider = SimulatedBankBindingGuard.ProviderKey }));
                var existing = await db.Set<SimulatedBankBinding>().IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, token);
                if (existing is not null) {
                    if (existing.Fingerprint != fingerprint || existing.RevokedUtc is not null) throw SimulatedBankBindingGuard.Denied("This generation/account already has a different or revoked immutable binding.");
                    await guard.RequireAsync(companyId, id, token); return Map(existing);
                }
                if (await db.BankAccountMappings.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.CompanyBankAccountId == account.Id && x.IsCurrent, token))
                    throw SimulatedBankBindingGuard.Denied("This account is already mapped. Choose a dedicated unmapped simulation account.");
                var now = clock.GetUtcNow().UtcDateTime;
                var b = new SimulatedBankBinding(id, companyId, account.Id, r.Generation, r.Currency, r.PaymentOutcome, actor, fingerprint, now);
                var connection = new BankConnection(id, companyId, SimulatedBankBindingGuard.ProviderKey, SimulatedBankBindingGuard.Institution(id), "Simulated bank — no live funds", actor, now);
                connection.Activate(null, BankConnectionHealthStatuses.Healthy, now);
                var consent = new BankConsentVersion(Guid.NewGuid(), companyId, id, 1, SimulatedBankBindingGuard.Consent(id), BankConsentStatuses.Active, now, null, now);
                var discovered = new BankDiscoveredAccount(Guid.NewGuid(), companyId, id, SimulatedBankBindingGuard.Consent(id), "Simulated account", account.MaskedAccountNumber, r.Currency,
                    BankAccountOwnershipStatuses.Verified, "Owner-approved simulated account; no external ownership claim.", now, SimulatedBankBindingGuard.Consent(id));
                db.AddRange(connection, consent, discovered, b,
                    new BankAccountMapping(Guid.NewGuid(), companyId, discovered.Id, account.Id, 1, actor, "Explicit simulated account binding", now));
                foreach (var capability in new[] { BankProviderCapabilities.Accounts, BankProviderCapabilities.Transactions, BankProviderCapabilities.Balances, BankProviderCapabilities.PaymentInitiation })
                    db.Add(new BankConnectionCapabilityGrant(Guid.NewGuid(), companyId, id, consent.Id, capability, now));
                await credentials.StoreAsync(companyId, id, new(fingerprint, null, "simulated", null), now, token);
                Audit(companyId, id, actor, "simulated_bank_configured", "Owner bound a simulated bank account; no live funds or external credentials.");
                await db.SaveChangesAsync(token); return Map(b);
            }, token), ct);
    }
    public async Task RevokeAsync(Guid companyId, Guid bindingId, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct);
        var b = await BindingAsync(companyId, bindingId, ct);
        await boundary.ExecuteAsync(new(companyId, b.Generation, actor, $"simulated-revoke:{bindingId:N}"), "generation", token => MutateAsync(db, companyId, async () => {
            b = await db.Set<SimulatedBankBinding>().IgnoreQueryFilters().SingleAsync(x => x.CompanyId == companyId && x.Id == bindingId, token);
            b.Revoke(clock.GetUtcNow().UtcDateTime);
            (await db.BankConnections.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == companyId && x.Id == bindingId, token)).Revoke("Simulated binding revoked by owner.", clock.GetUtcNow().UtcDateTime);
            Audit(companyId, bindingId, actor, "simulated_bank_revoked", "Simulated execution and feeds revoked; retained evidence is preserved.");
            await db.SaveChangesAsync(token); return true;
        }, token), ct);
    }
    public async Task<IReadOnlyList<SimulatedBankTransactionDto>> InsertAsync(Guid companyId, InsertSimulatedBankInputsRequest r, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct);
        if (r.Inputs is null || r.Inputs.Count is < 1 or > 100 || r.Inputs.Any(x => x is null) || r.Inputs.Select(x => x.BusinessKey).Distinct(StringComparer.Ordinal).Count() != r.Inputs.Count)
            throw SimulatedBankBindingGuard.Denied("Insert 1–100 distinct stable transaction keys.");
        return await boundary.ExecuteAsync<IReadOnlyList<SimulatedBankTransactionDto>>(new(companyId, r.Generation, actor, "simulated-input:" + SimulatedBankBindingGuard.Hash(JsonSerializer.Serialize(r))), "generation", token =>
            MutateAsync<IReadOnlyList<SimulatedBankTransactionDto>>(db, companyId, async () => {
                var b = await guard.RequireAsync(companyId, r.BindingId, token);
                var result = new List<SimulatedBankTransactionDto>();
                var count = await db.Set<SimulatedBankTransaction>().IgnoreQueryFilters().CountAsync(x => x.CompanyId == companyId && x.BindingId == b.Id, token);
                foreach (var input in r.Inputs) {
                    var hash = SimulatedBankBindingGuard.Hash(JsonSerializer.Serialize(input));
                    var existing = await db.Set<SimulatedBankTransaction>().IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.BindingId == b.Id && x.BusinessKey == input.BusinessKey, token);
                    if (existing is not null) {
                        if (existing.Fingerprint != hash) throw SimulatedBankBindingGuard.Denied("A stable transaction key was replayed with different content.");
                        result.Add(Map(existing)); continue;
                    }
                    if (string.IsNullOrWhiteSpace(input.BusinessKey) || input.BusinessKey.Length > 100 || input.BusinessKey != input.BusinessKey.Trim().ToLowerInvariant() || input.BusinessKey.StartsWith("payment:", StringComparison.OrdinalIgnoreCase) ||
                        input.Amount == 0 || (input.Amount < -1000000 || input.Amount > 1000000) || decimal.Round(input.Amount, 2) != input.Amount || input.Currency != b.Currency ||
                        input.BookedUtc.Kind != DateTimeKind.Utc || Math.Abs((input.BookedUtc - clock.GetUtcNow().UtcDateTime).TotalDays) > 365 ||
                        string.IsNullOrWhiteSpace(input.Reference) || input.Reference.Length > 200 || string.IsNullOrWhiteSpace(input.Counterparty) || input.Counterparty.Length > 200 || ++count > 10000)
                        throw SimulatedBankBindingGuard.Denied("Use bounded simulated amounts, UTC dates within one year, account currency, reference and counterparty; maximum 10,000 rows per binding.");
                    var row = new SimulatedBankTransaction(SimulatedBankBindingGuard.Identity($"{b.Id:N}:{input.BusinessKey}"), companyId, b.Id, input.BusinessKey, input.Amount, input.Currency, input.BookedUtc, input.Reference, input.Counterparty, hash);
                    db.Add(row); result.Add(Map(row));
                }
                Audit(companyId, b.Id, actor, "simulated_bank_inputs", "Persisted bounded synthetic input for ordinary bank feed ingestion.");
                await db.SaveChangesAsync(token); return result;
            }, token), ct);
    }
    public async Task<IReadOnlyList<SimulatedBankTransactionDto>> TransactionsAsync(Guid companyId, Guid bindingId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct); await BindingAsync(companyId, bindingId, ct);
        return (await db.Set<SimulatedBankTransaction>().IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && x.BindingId == bindingId)
            .OrderBy(x => x.BookedUtc).ThenBy(x => x.Id).Take(10000).ToListAsync(ct)).Select(Map).ToArray();
    }
    internal async Task<Guid> OwnerAsync(Guid companyId, CancellationToken ct)
    {
        var actor = (await users.GetCurrentUserAsync(ct))?.Id ?? throw new UnauthorizedAccessException();
        if (!await db.CompanyMemberships.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.UserId == actor && x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct)) throw new UnauthorizedAccessException();
        if (!await db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.IsTestCompany && !x.IsDemoTenant, ct)) throw SimulatedBankBindingGuard.Denied("A persistent test company is required.");
        return actor;
    }
    private async Task<SimulatedBankBinding> BindingAsync(Guid companyId, Guid id, CancellationToken ct) => await db.Set<SimulatedBankBinding>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct) ?? throw SimulatedBankBindingGuard.Denied("The binding does not belong to this company.");
    private void Audit(Guid companyId, Guid bindingId, Guid actor, string action, string text) => db.Add(new BankConnectionAuditEvent(Guid.NewGuid(), companyId, bindingId, actor, action, "succeeded", text, null, null, null, "simulated", clock.GetUtcNow().UtcDateTime));
    internal static SimulatedBankBindingDto Map(SimulatedBankBinding b) => new(b.Id, b.Id, b.AccountId, b.Generation, b.Currency, b.PaymentOutcome, b.RevokedUtc is not null, b.Fingerprint);
    internal static SimulatedBankTransactionDto Map(SimulatedBankTransaction t) => new(t.Id, t.BusinessKey, t.Amount, t.Currency, t.BookedUtc, t.Reference, t.Counterparty, t.ExecutionId);
    internal static async Task<T> MutateAsync<T>(VirtualCompanyDbContext db, Guid companyId, Func<Task<T>> action, CancellationToken ct)
    {
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () => {
            await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
            if (db.Database.IsSqlServer()) {
                await db.Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource={"test-company-generation:" + companyId.ToString("D")}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000; IF @r < 0 THROW 51000, 'Simulation generation is busy.', 1;", ct);
                await db.Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource={"simulated-bank:" + companyId.ToString("D")}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000; IF @r < 0 THROW 51000, 'Simulation is busy.', 1;", ct);
            }
            var result = await action(); if (tx is not null) await tx.CommitAsync(ct); return result;
        });
    }
}
