using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class SimulatedBankBindingGuard(VirtualCompanyDbContext db, ITestCompanyExecutionBoundary boundary)
    : ITestCompanyProviderBindingVerifier, ITestCompanyPaymentRouteGuard, ITestCompanyFinancialDispatchPolicy
{
    public const string ProviderKey = "test-company-simulated";
    public string Provider => ProviderKey;
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    public static Guid Identity(string value) => new(SHA256.HashData(Encoding.UTF8.GetBytes(value))[..16]);
    public static string Consent(Guid id) => $"simulated:{id:N}";
    public static string Institution(Guid id) => $"simulated:{id:N}";
    public static TestCompanyException Denied(string message) => new("test_company_simulated_binding_denied", message);

    public async Task<SimulatedBankBinding> RequireAsync(Guid companyId, Guid bindingId, CancellationToken ct, bool checkExecution = true)
    {
        var b = await db.Set<SimulatedBankBinding>().IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == bindingId, ct)
            ?? throw Denied("Select a persisted simulated binding in this company.");
        var generation = TestCompanyExecutionContext.Current is { } current && current.CompanyId == companyId ? current.Generation : b.Generation;
        if (checkExecution) await boundary.CheckAsync(companyId, generation, ct);
        if (generation != b.Generation || b.RevokedUtc is not null ||
            !await db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.IsTestCompany && !x.IsDemoTenant, ct) ||
            !await db.TestCompanyProfiles.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.ExecutionGeneration == b.Generation && x.ExecutionLifecycle == "active", ct) ||
            !await db.CompanyMemberships.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.UserId == b.ConfiguredByUserId && x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct) ||
            !await db.BankConnections.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.Id == b.Id && x.ProviderKey == ProviderKey && (x.InstitutionId == Institution(b.Id) || x.InstitutionId == "simulated") && x.Status == BankConnectionStatuses.Active, ct) ||
            !await db.CompanyBankAccounts.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.Id == b.AccountId && x.Currency == b.Currency && x.IsActive, ct) ||
            !await db.BankConsentVersions.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.ConnectionId == b.Id && x.ProviderConsentId == Consent(b.Id) && x.Status == BankConsentStatuses.Active, ct) ||
            !await (from map in db.BankAccountMappings.IgnoreQueryFilters()
                    join account in db.BankDiscoveredAccounts.IgnoreQueryFilters() on map.DiscoveredAccountId equals account.Id
                    where map.CompanyId == companyId && account.CompanyId == companyId && account.ConnectionId == b.Id &&
                        map.CompanyBankAccountId == b.AccountId && map.IsCurrent && account.IsAvailable && account.Currency == b.Currency &&
                        account.ProviderAccessReference == Consent(b.Id) && account.OwnershipStatus == BankAccountOwnershipStatuses.Verified
                    select map.Id).AnyAsync(ct))
            throw Denied("The simulated company, generation, owner, consent or account binding changed. Execution is blocked.");
        return b;
    }

    public async Task CheckAsync(Guid companyId, Guid connectionId, Guid accountId, CancellationToken ct)
    {
        var company = await db.Companies.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.Id == companyId, ct)
            ?? throw Denied("Company context is unavailable.");
        var connection = await db.BankConnections.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == connectionId, ct);
        if (!company.IsTestCompany && !company.IsDemoTenant && connection?.ProviderKey != ProviderKey) return;
        if (company.IsDemoTenant || connection?.ProviderKey != ProviderKey) throw Denied("Test companies can only execute the persisted simulated payment route.");
        var b = await RequireAsync(companyId, connectionId, ct);
        if (b.AccountId != accountId) throw Denied("The payment debit account does not match the simulated binding.");
    }

    public async Task<TestCompanyProviderBindingDecision> VerifyAsync(TestCompanyProviderBindingRequest r, CancellationToken ct)
    {
        try
        {
            var b = await RequireAsync(r.CompanyId, r.ConnectionId, ct);
            var allowed = r.Provider == ProviderKey && r.Mode == "simulated" && r.Generation == b.Generation && r.OrganisationId is null && r.BindingFingerprint == b.Fingerprint;
            return new(allowed, "simulated", ProviderKey, b.Id, null, b.Fingerprint, allowed ? "simulated_binding_verified" : "test_company_provider_binding_changed");
        }
        catch (TestCompanyException ex) { return new(false, "simulated", ProviderKey, r.ConnectionId, null, null, ex.Code); }
    }

    public async Task<TestCompanyActionDecision> EvaluateAsync(Guid companyId, CancellationToken ct)
    {
        var ids = await db.Set<SimulatedBankBinding>().IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.RevokedUtc == null).Select(x => x.Id).ToListAsync(ct);
        foreach (var id in ids)
            try { await RequireAsync(companyId, id, ct); return new(true, "simulated_route_recheck_required", "Only the exact persisted simulated route may execute after ordinary approval checks."); }
            catch (TestCompanyException) { }
        return new(false, "test_company_simulated_binding_denied", "Configure an active simulated bank binding before dispatching test payments.");
    }
}
