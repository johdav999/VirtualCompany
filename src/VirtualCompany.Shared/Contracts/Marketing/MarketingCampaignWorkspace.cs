namespace VirtualCompany.Shared.Contracts.Marketing;

public sealed record MarketingCampaignCard(Guid Id, string Name, string Status, string? Objective, decimal? Target,
    string? Unit, DateTime? TargetDate, decimal? Budget, string? Currency, DateTime UpdatedUtc)
{
    public string? Goal { get; init; }
}
