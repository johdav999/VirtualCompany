namespace VirtualCompany.Application.Marketing;

public sealed record MarketingCampaignDefaults(string? Currency, string? Language, string? TimeZone, DateOnly Today,
    IReadOnlyList<VirtualCompany.Shared.Contracts.Products.OfferingRevisionDto>? Offerings = null);
public sealed record CreateMarketingCampaign(Guid RequestId, string Name, string Goal, decimal Target, string Metric,
    string Audience, string Offer, string CallToAction, decimal? Budget, string Currency, string Language,
    string TimeZone, DateOnly LaunchOn, DateOnly Through, string Channel,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    Guid? OfferingRevisionId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool NoOfferRequired = false);
public sealed record MarketingCampaignCreated(Guid CampaignId, Guid BriefId);
public sealed record MarketingCampaignGoalEdit(long Version, string? Goal, string? Metric, string? Unit, decimal? Target,
    DateOnly? TargetOn, decimal? Budget, string? Currency, bool Editable);
