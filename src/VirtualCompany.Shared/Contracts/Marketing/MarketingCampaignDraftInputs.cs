namespace VirtualCompany.Application.Marketing;

public sealed record MarketingCampaignDraftInputs(Guid? AgentId, string? Offer, string? CallToAction, string? Channel);
