using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class BillIntakeReviewPolicy(VirtualCompanyDbContext db) : IBillIntakeReviewPolicy
{
    public async Task<IReadOnlyList<BillValidationFindingDto>> EvaluateAsync(Guid companyId, decimal? total, string? currency, CancellationToken ct)
    {
        var policy = await db.FinancePolicyConfigurations.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId, ct);
        return policy is not null && currency == policy.ApprovalCurrency && total > policy.BillApprovalThreshold
            ? [new("high_value_review", "The invoice exceeds the company's bill approval threshold. Request clarification or reject it in ordinary bill review before proceeding.", BillValidationSeverity.Warning, "totalAmount")]
            : [];
    }
}
