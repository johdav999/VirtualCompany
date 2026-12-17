namespace VirtualCompany.Application.Marketing;

public sealed class MarketingDraftContextException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

public sealed class MarketingCampaignInputException(string code) : ArgumentException(code)
{
    public string Code { get; } = code;
}

public partial interface IMarketingOperationsService
{
    Task<MarketingCampaignDefaults> GetCampaignDefaultsAsync(Guid companyId, CancellationToken ct);
    Task<MarketingCampaignCreated> CreateCampaignAsync(Guid companyId, Guid userId, CreateMarketingCampaign request, CancellationToken ct);
}
