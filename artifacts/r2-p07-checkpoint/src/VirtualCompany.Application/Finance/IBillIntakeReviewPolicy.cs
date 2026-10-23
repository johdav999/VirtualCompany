namespace VirtualCompany.Application.Finance;

public interface IBillIntakeReviewPolicy
{
    Task<IReadOnlyList<BillValidationFindingDto>> EvaluateAsync(Guid companyId, decimal? total, string? currency, CancellationToken ct);
}
