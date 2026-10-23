using VirtualCompany.Shared.Contracts.Marketing;
namespace VirtualCompany.Application.Marketing;
public interface IMarketingVideoPublicationService
{
    Task<MarketingChannelActionDto> ResumeAsync(Guid companyId, Guid userId, Guid actionId, CancellationToken ct);
    Task<MarketingChannelActionDto> RequestAsync(Guid companyId, Guid userId, Guid videoId, PublishMarketingVideoRequest request, CancellationToken ct);
}
public interface IMarketingVideoChannelPublisher
{
    Task<MarketingChannelDispatchResult> ReconcileVideoAsync(string reference, string secretReference, CancellationToken ct);
    Task<MarketingChannelDispatchResult> PublishVideoAsync(string destination, string caption, byte[] content, string secretReference, CancellationToken ct);
}
