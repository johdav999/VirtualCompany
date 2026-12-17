using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Application.Marketing;

public interface IMarketingRecordingNarrationService
{
    Task<MarketingRecordingNarrationConfiguration> GetConfigurationAsync(Guid companyId, Guid agentId, CancellationToken ct);

    Task<byte[]> GenerateAsync(Guid companyId, Guid agentId, Guid actorUserId,
        MarketingRecordingNarrationRequest request, CancellationToken ct);
}
