using System.Text.Json.Serialization;

namespace VirtualCompany.Shared.Contracts.Products;

[JsonConverter(typeof(WireEnumJsonConverter))]
public enum ProductFeedbackSourceKind
{
    SalesNote = 1,
    SupportCase = 2
}

public sealed record LinkedProductFeedbackDto(Guid Id, Guid ProductId, ProductFeedbackSourceKind Kind,
    string Summary, DateTime OccurredAtUtc, string? Title, Guid? DealId = null, Guid? LeadId = null);

public sealed record ProductFeedbackProductDto(Guid Id, string Name);

public sealed record ProductFeedbackLinkDto(Guid? ProductId, IReadOnlyList<ProductFeedbackProductDto> Products);

public sealed record SetProductFeedbackLinkRequest(Guid? ProductId, Guid? ExpectedProductId);
