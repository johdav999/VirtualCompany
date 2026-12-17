using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Application.Products;

public interface IProductFeedbackSourceService
{
    Task<IReadOnlyList<LinkedProductFeedbackDto>> ReadLinkedAsync(Guid companyId, CancellationToken ct);

    Task<ProductFeedbackLinkDto?> GetAsync(Guid companyId, ProductFeedbackSourceKind kind, Guid sourceId, CancellationToken ct);

    Task<bool> SetAsync(Guid companyId, ProductFeedbackSourceKind kind, Guid sourceId, SetProductFeedbackLinkRequest request, CancellationToken ct);
}
