using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Sales;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Sales;

public sealed class DemoTenantExternalSideEffectPolicy(VirtualCompanyDbContext dbContext)
    : IDemoTenantExternalSideEffectPolicy
{
    public async Task<DemoExternalSideEffectDecision> EvaluateAsync(
        Guid companyId,
        string actionType,
        CancellationToken cancellationToken)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("CompanyId is required.", nameof(companyId));
        if (string.IsNullOrWhiteSpace(actionType)) throw new ArgumentException("ActionType is required.", nameof(actionType));

        var company = await dbContext.Companies.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Id == companyId)
            .Select(x => new { x.IsDemoTenant, x.IsTestCompany })
            .SingleOrDefaultAsync(cancellationToken);

        if (company?.IsTestCompany == true)
            return new(false, TestCompanyReasonCodes.ExternalActionsDisabled, "External actions are disabled for this test company.");

        return company?.IsDemoTenant == true
            ? new DemoExternalSideEffectDecision(
                false,
                DemoScenarioProblemCodes.ExternalSideEffectBlocked,
                $"External action '{actionType.Trim()}' is blocked because this is a synthetic demo tenant.")
            : new DemoExternalSideEffectDecision(true, "not_demo_tenant", "Normal company side-effect policy applies.");
    }
}

