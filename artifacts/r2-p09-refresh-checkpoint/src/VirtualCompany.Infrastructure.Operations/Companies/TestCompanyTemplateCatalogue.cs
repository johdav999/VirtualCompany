using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

public sealed class TestCompanyTemplateCatalogue(VirtualCompanyDbContext db, ICurrentUserCompanyService users,
    ITestCompanyTemplateRegistry templates, ITestCompanyPolicyService policies,
    IEnumerable<ITestCompanyScenarioDescriptor> scenarios) : ITestCompanyTemplateCatalogue
{
    public async Task<IReadOnlyList<TestCompanyTemplateDto>> ListAsync(Guid companyId, CancellationToken ct)
    {
        var user = await users.GetCurrentUserAsync(ct) ?? throw new UnauthorizedAccessException();
        if (!await db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId &&
            x.UserId == user.Id && x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct))
            throw new UnauthorizedAccessException("Active owner access is required to discover test company templates.");
        if (!await db.Companies.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.Id == companyId && x.IsTestCompany && !x.IsDemoTenant, ct))
            throw new TestCompanyException(TestCompanyPopulationReasonCodes.Invalid, "Templates require a persistent test company.");
        var profile = await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == companyId, ct);
        var policy = await policies.GetAsync(companyId, ct);
        var capabilities = scenarios.Select(s => s.Capability).ToArray();
        TestCompanyTemplateScenarioDto Scenario(string key, bool ready, string reason)
        {
            var implemented = capabilities.Any(c => c.Key == key && c.Version == 1 && c.Available);
            return new(key, 1, implemented, implemented && ready && profile.ExecutionLifecycle == "active",
                !implemented ? "handler_unavailable" : profile.ExecutionLifecycle != "active" ? "test_company_generation_fenced" : reason);
        }
        // These are the implemented R1 scenarios only. Invoice readiness still belongs to
        // its normal setup/approval endpoints; a template never grants issue/send authority.
        var defaults = new[] { Scenario("supplier_bill", policy.EmailReady, policy.EmailReady ? "ready" : "email_policy_required"),
            Scenario("customer_invoice", false, "customer_invoice_setup_and_approval_required") };
        return templates.Definitions.Select(d => new TestCompanyTemplateDto(d.Identity, d.Version, d.Name, d.Description,
            int.MinValue, int.MaxValue, new(2000, 1, 1), new(2100, 12, 31), 366, d.OpeningCash, d.Sizes,
            ["Six neutral ledger accounts; balanced opening cash/equity; incomplete accounting setup.",
             "Fictional counterparties and unverified customer billing profiles; persisted product catalogue.",
             "Unpaid draft invoices/bills, independent cash history and coherent closing balances; no settlement or statutory acceptance."], defaults)
            { ScenarioDefaults = new(1, 1, "draft", d.PaymentDays, "explicit_business_date") }).ToArray();
    }
}
