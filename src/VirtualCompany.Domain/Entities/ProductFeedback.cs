namespace VirtualCompany.Domain.Entities;

public sealed class ProductFeedback : ICompanyOwnedEntity
{
    public Guid Id { get; init; }
    public Guid CompanyId { get; init; }
    public Guid ProductId { get; init; }
    public string Summary { get; init; } = null!;
    public DateTime CreatedAtUtc { get; init; }
}
