using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Application.Marketing;

public interface IMarketingPublishingCalendar
{
    Task<PublishingCalendarWeek> ReadAsync(Guid companyId, DateOnly? week, Guid? campaignId, CancellationToken ct);
    Task<PublishingPostReceipt> PrepareAsync(Guid companyId, Guid userId, ScheduleApprovedPost request, CancellationToken ct);
    Task<PublishingPostReceipt> MoveAsync(Guid companyId, Guid userId, Guid actionId, MovePublishingPost request, CancellationToken ct);
}

public sealed class MarketingPublishingConflictException(string reason) : InvalidOperationException(reason);
