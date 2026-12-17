using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Application.Products;

public interface IProductPlanningService
{
    Task<ProductPlanningDto> GetAsync(Guid companyId, CancellationToken ct);

    Task<ProductFeedbackDto> AddFeedbackAsync(Guid companyId, AddProductFeedbackRequest request, CancellationToken ct);

    Task<bool> RemoveFeedbackAsync(Guid companyId, Guid id, CancellationToken ct);

    Task<ProductRoadmapItemDto?> SaveItemAsync(Guid companyId, SaveProductRoadmapItemRequest request, CancellationToken ct);
}

public sealed class ProductPlanningConflictException : Exception;
