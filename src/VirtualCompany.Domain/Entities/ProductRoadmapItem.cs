namespace VirtualCompany.Domain.Entities;

public enum RoadmapHorizon
{
    Now = 1,
    Next = 2,
    Later = 3
}

public sealed class ProductRoadmapItem : ICompanyOwnedEntity
{
    public Guid Id { get; init; }
    public Guid CompanyId { get; init; }
    public Guid ProductId { get; set; }
    public string Title { get; set; } = null!;
    public string NextAction { get; set; } = null!;
    public Guid OwnerId { get; set; }
    public RoadmapHorizon Horizon { get; set; }
    public bool IsCompleted { get; set; }
    public string? TrackerUrl { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public CompanyMembership Owner { get; private set; } = null!;
}
