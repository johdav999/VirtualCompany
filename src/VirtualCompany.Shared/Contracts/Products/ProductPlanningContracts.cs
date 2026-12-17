using System.Text.Json.Serialization;

namespace VirtualCompany.Shared.Contracts.Products;

public static class ProductPlanningLimits
{
    public const int FeedbackLength = 1000;
    public const int TitleLength = 160;
    public const int NextActionLength = 500;
    public const int TrackerUrlLength = 2048;
}

public sealed record ProductPlanningDto(bool CanManage, IReadOnlyList<ProductFeedbackDto> Feedback,
    IReadOnlyList<ProductRoadmapItemDto> Items, IReadOnlyList<ProductPlanningOwnerDto> Owners)
{
    public IReadOnlyList<LinkedProductFeedbackDto> LinkedFeedback { get; init; } = [];
}

public sealed record ProductFeedbackDto(Guid Id, Guid ProductId, string Summary, DateTime CreatedAtUtc);

public sealed record ProductRoadmapItemDto(Guid Id, Guid ProductId, string Title, string NextAction, Guid OwnerId,
    string OwnerName, ProductRoadmapHorizon Horizon, bool IsCompleted, string? TrackerUrl, DateTime UpdatedAtUtc);

public sealed record ProductPlanningOwnerDto(Guid Id, string Name)
{
    public bool IsActive { get; init; } = true;
}

[JsonConverter(typeof(WireEnumJsonConverter))]
public enum ProductRoadmapHorizon
{
    Now = 1,
    Next = 2,
    Later = 3
}

public sealed record AddProductFeedbackRequest(Guid ProductId, string Summary);

public sealed record SaveProductRoadmapItemRequest(Guid ProductId, string Title, string NextAction, Guid OwnerId,
    ProductRoadmapHorizon Horizon, bool IsCompleted, string? TrackerUrl, Guid? Id = null, DateTime? ExpectedUpdatedAtUtc = null);
