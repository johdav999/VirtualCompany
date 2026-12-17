using System.Globalization;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Web.Services;

public sealed partial class MarketingApiClient
{
    public Task<PublishingCalendarWeek> PublishingWeekAsync(Guid company, DateOnly? week, Guid? campaign, CancellationToken ct = default)
    {
        var date = week?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return GetAsync<PublishingCalendarWeek>(company, $"api/marketing/publishing-calendar?week={date}&campaignId={campaign:D}", ct);
    }

    public Task<PublishingPostReceipt> PreparePublishingPostAsync(Guid company, ScheduleApprovedPost post, CancellationToken ct = default) =>
        SendAsync<ScheduleApprovedPost, PublishingPostReceipt>(company, HttpMethod.Post, "api/marketing/publishing-calendar", post, ct);

    public Task<PublishingPostReceipt> MovePublishingPostAsync(Guid company, Guid action, MovePublishingPost move, CancellationToken ct = default) =>
        SendAsync<MovePublishingPost, PublishingPostReceipt>(company, HttpMethod.Post, $"api/marketing/publishing-calendar/{action:D}/move", move, ct);
}
