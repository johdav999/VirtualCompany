namespace VirtualCompany.Shared.Contracts.Marketing;

public sealed record PublishingCalendarWeek(DateOnly Monday, string TimeZone, bool DeliveryEnabled,
    IReadOnlyList<PublishingCalendarPost> Posts, IReadOnlyList<PublishingDestination> Destinations,
    IReadOnlyList<PublishingCopy> AvailableCopy, IReadOnlyList<PublishingMilestone> Milestones, bool CanManage = false);
public sealed record PublishingMilestone(Guid Id, string Kind, string Name, DateTime StartsUtc, DateTime EndsUtc, string? Link);

public sealed record PublishingCalendarPost(Guid Id, Guid? CampaignId, Guid? BriefId, string? BriefTitle,
    string Channel, string Destination, string Content, string Format, DateTime? ScheduledUtc,
    string Status, Guid? ApprovalId, int Version, bool CanMove, string? MediaUrl);

public sealed record PublishingDestination(Guid Id, string Channel, string Name, string Format, int? CharacterLimit = null);
public sealed record PublishingCopy(Guid VariantId, Guid BriefId, int BriefVersion, string Title,
    string VariantName, string Content, Guid? CampaignId);
public sealed record ScheduleApprovedPost(Guid DestinationId, Guid VariantId, int BriefVersion,
    DateTimeOffset ScheduledAt, Guid? CampaignId = null, string? ImageUrl = null);
public sealed record MovePublishingPost(int ExpectedVersion, DateTimeOffset ScheduledAt);
public sealed record PublishingPostReceipt(Guid ActionId);
