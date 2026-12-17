using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

public sealed class MarketingPublishingCalendar(VirtualCompanyDbContext db, IMarketingDeliveryService delivery,
    IAuditEventWriter audit, IOptions<MarketingChannelDeliveryOptions> options, IEnumerable<IMarketingChannelAdapter> adapters) : IMarketingPublishingCalendar
{
    private readonly Dictionary<string, int> characterLimits = adapters.OfType<BoundedSocialChannelAdapter>()
        .ToDictionary(a => a.Provider, a => a.CharacterLimit, StringComparer.OrdinalIgnoreCase);
    public async Task<PublishingCalendarWeek> ReadAsync(Guid companyId, DateOnly? week, Guid? campaignId, CancellationToken ct)
    {
        var company = await db.Companies.AsNoTracking().Where(x => x.Id == companyId).Select(x => new { x.Timezone }).SingleAsync(ct);
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(company.Timezone ?? "", out var found) ? found : TimeZoneInfo.Utc;
        var day = week ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
        if (day.Year is < 1900 or > 9900) throw new ArgumentOutOfRangeException(nameof(week));
        var monday = day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
        var start = TimeZoneInfo.ConvertTimeToUtc(monday.ToDateTime(TimeOnly.MinValue), zone);
        var end = TimeZoneInfo.ConvertTimeToUtc(monday.AddDays(7).ToDateTime(TimeOnly.MinValue), zone);
        var destinations = await Destinations(companyId).OrderBy(x => x.DisplayName).ToListAsync(ct);
        var posts = await (from action in db.MarketingChannelActions.AsNoTracking()
                           join connection in db.MarketingChannelConnections on new { action.CompanyId, Id = action.MarketingChannelConnectionId }
                               equals new { connection.CompanyId, connection.Id }
                           join linked in db.MarketingContentBriefs.AsNoTracking() on new { action.CompanyId, Id = action.MarketingContentBriefId }
                               equals new { linked.CompanyId, Id = (Guid?)linked.Id } into links
                           from brief in links.DefaultIfEmpty()
                           where action.CompanyId == companyId && (campaignId == null || (action.SalesCampaignId ?? (brief == null ? null : brief.SalesCampaignId)) == campaignId)
                               && ((action.ScheduledUtc >= start && action.ScheduledUtc < end) ||
                                   (action.ScheduledUtc == null && action.Status != "cancelled" && action.Status != "delivered"))
                           orderby action.ScheduledUtc, action.Id
                           select new { Action = action, connection.Provider,
                               JourneyStep = db.MarketingJourneyStepAttempts.Any(s => s.CompanyId == companyId && s.MarketingChannelActionId == action.Id),
                               Campaign = action.SalesCampaignId ?? (brief == null ? null : brief.SalesCampaignId),
                               Title = brief == null ? null : brief.Title }).ToListAsync(ct);
        var byReference = destinations.ToDictionary(d => (d.ConnectionId, d.ProviderReference));
        var rows = posts.Select(row =>
        {
            var a = row.Action;
            byReference.TryGetValue((a.MarketingChannelConnectionId, a.DestinationReference), out var destination);
            return new PublishingCalendarPost(a.Id, row.Campaign, a.MarketingContentBriefId, row.Title,
                Channel(row.Provider, a.ActionType), destination?.DisplayName ?? a.DestinationReference,
                PayloadText(a.PayloadJson, "text") ?? "", a.ActionType, a.ScheduledUtc, a.Status, a.ApprovalRequestId,
                a.Version, !row.JourneyStep && Movable(a) && destination?.Supports(a.ActionType) == true, PublicImage(PayloadText(a.PayloadJson, "imageUrl")));
        }).ToArray();
        var (_, milestones) = await MarketingPlanningCalendar.ReadAsync(db, companyId, start, end, ct, campaignId: campaignId);
        return new(monday, zone.Id, options.Value.Enabled, rows,
            destinations.Where(d => d.Format != null && d.Supports(d.Format)).Select(d =>
                new PublishingDestination(d.Id, Channel(d.Provider, d.Format!), d.DisplayName, d.Format!,
                    characterLimits.TryGetValue(d.Provider, out var limit) ? limit : null)).ToArray(),
            await Copies(companyId, campaignId).ToListAsync(ct),
            milestones.Select(x => new PublishingMilestone(x.Id, x.Kind, x.Name, x.StartsUtc, x.EndsUtc, x.NavigationTarget)).ToArray());
    }

    public Task<PublishingPostReceipt> PrepareAsync(Guid companyId, Guid userId, ScheduleApprovedPost request, CancellationToken ct) =>
        InTransaction(async () =>
        {
            RequireFuture(request.ScheduledAt);
            var copy = await Copies(companyId, request.CampaignId, request.VariantId).SingleOrDefaultAsync(ct);
            if (copy == null || copy.BriefVersion != request.BriefVersion) throw Conflict("CopyChanged");
            var destination = await Destinations(companyId).SingleOrDefaultAsync(x => x.Id == request.DestinationId, ct);
            if (destination?.Format is not string format || !destination.Supports(format)) throw Conflict("DestinationUnavailable");
            if (characterLimits.TryGetValue(destination.Provider, out var limit) && copy.Content.Length > limit) throw Conflict("CopyTooLong");
            string? imageUrl = null;
            if (format == "publish_instagram_media")
                imageUrl = PublicImage(request.ImageUrl) ?? throw Conflict("PublicImageRequired");
            var payload = JsonSerializer.Serialize(new { text = copy.Content, imageUrl, calendarVariantId = copy.VariantId, briefId = copy.BriefId });
            var result = await delivery.PrepareActionAsync(companyId, new(destination.ConnectionId, copy.CampaignId, copy.BriefId,
                destination.ProviderReference, format, payload, request.ScheduledAt.UtcDateTime, ""), ct);
            if (result.Status == "cancelled") throw Conflict("SlotCancelled");
            await Record(companyId, userId, result.Id, "marketing.calendar.prepare", request.ScheduledAt, null, ct);
            return new PublishingPostReceipt(result.Id);
        }, ct);

    public Task<PublishingPostReceipt> MoveAsync(Guid companyId, Guid userId, Guid actionId, MovePublishingPost request, CancellationToken ct) =>
        InTransaction(async () =>
        {
            var source = await db.MarketingChannelActions.SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == actionId, ct)
                ?? throw new KeyNotFoundException();
            var key = $"calendar-move:{actionId:N}:{request.ExpectedVersion}:{request.ScheduledAt.UtcTicks}";
            var prior = await db.MarketingChannelActions.AsNoTracking().Where(x => x.CompanyId == companyId && x.IdempotencyKey == key)
                .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
            if (prior.HasValue) return new PublishingPostReceipt(prior.Value);
            RequireFuture(request.ScheduledAt);
            if (!Movable(source) || source.Version != request.ExpectedVersion || source.ScheduledUtc == request.ScheduledAt.UtcDateTime ||
                await db.MarketingJourneyStepAttempts.AnyAsync(s => s.CompanyId == companyId && s.MarketingChannelActionId == actionId, ct))
                throw Conflict("ScheduleChanged");
            var destination = await Destinations(companyId).SingleOrDefaultAsync(d => d.ConnectionId == source.MarketingChannelConnectionId
                && d.ProviderReference == source.DestinationReference, ct);
            if (destination?.Supports(source.ActionType) != true) throw Conflict("DestinationUnavailable");
            if (source.MarketingContentBriefId.HasValue && !await db.MarketingContentBriefs.AnyAsync(x => x.CompanyId == companyId &&
                    x.Id == source.MarketingContentBriefId && x.Version == source.ContentBriefVersion && x.Status == MarketingStatuses.Approved, ct))
                throw Conflict("CopyChanged");
            var replacement = new MarketingChannelAction(Guid.NewGuid(), companyId, source.MarketingChannelConnectionId,
                source.SalesCampaignId, source.MarketingContentBriefId, source.DestinationReference, source.ActionType,
                source.PayloadJson, request.ScheduledAt.UtcDateTime, key, source.ContentBriefVersion);
            source.Cancel();
            db.MarketingChannelActions.Add(replacement);
            await db.SaveChangesAsync(ct);
            await Record(companyId, userId, replacement.Id, "marketing.calendar.reschedule", request.ScheduledAt, actionId, ct);
            return new PublishingPostReceipt(replacement.Id);
        }, ct);

    private IQueryable<PublishingCopy> Copies(Guid companyId, Guid? campaignId, Guid? variantId = null) =>
        from variant in db.MarketingContentVariants.AsNoTracking()
        join brief in db.MarketingContentBriefs on new { variant.CompanyId, Id = variant.MarketingContentBriefId } equals new { brief.CompanyId, brief.Id }
        where brief.CompanyId == companyId && brief.Status == MarketingStatuses.Approved && variant.Status == MarketingStatuses.Approved
            && (campaignId == null || brief.SalesCampaignId == campaignId) && (variantId == null || variant.Id == variantId)
            && (variant.ContentFormat == "social_post" || variant.ContentFormat == "text")
        orderby brief.Title, variant.Name
        select new PublishingCopy(variant.Id, brief.Id, brief.Version, brief.Title, variant.Name, variant.Body, brief.SalesCampaignId);

    private IQueryable<Destination> Destinations(Guid companyId) =>
        from d in db.MarketingChannelDestinations.AsNoTracking()
        join c in db.MarketingChannelConnections on new { d.CompanyId, Id = d.MarketingChannelConnectionId } equals new { c.CompanyId, c.Id }
        where d.CompanyId == companyId
        select new Destination { Id = d.Id, ConnectionId = c.Id, Provider = c.Provider, ProviderReference = d.ProviderReference,
            DisplayName = d.DisplayName, Type = d.DestinationType, Available = d.Status == "active" && c.Status == "connected" && c.HealthStatus == "healthy",
            Capabilities = d.CapabilitiesJson, ConnectionCapabilities = c.CapabilitiesJson };

    private static bool Movable(MarketingChannelAction action) => action.AttemptCount == 0 && action.ProviderReference == null &&
        action.Status is "proposed" or "awaiting_approval" or "queued";

    private static string Channel(string provider, string format) => provider switch
    {
        "meta" => format == "publish_instagram_media" ? "Instagram" : "Facebook", "linkedin" => "LinkedIn", "x" => "X", _ => provider
    };

    private static string? PayloadText(string json, string name)
    {
        try { using var doc = JsonDocument.Parse(json); return doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null; }
        catch (JsonException) { return null; }
    }

    private static string? PublicImage(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https"
        && uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.') && !uri.IsLoopback && uri.UserInfo.Length == 0 ? uri.AbsoluteUri : null;
    private static void RequireFuture(DateTimeOffset at) { if (at <= DateTimeOffset.UtcNow) throw Conflict("FutureRequired"); }
    private static MarketingPublishingConflictException Conflict(string reason) => new(reason);
    private Task Record(Guid company, Guid actor, Guid action, string operation, DateTimeOffset time, Guid? previous, CancellationToken ct) =>
        audit.WriteAsync(new AuditEventWriteRequest(company, AuditActorTypes.User, actor, operation, "marketing_channel_action",
            action.ToString("N"), "proposed", Metadata: new Dictionary<string, string?> { ["scheduledUtc"] = time.UtcDateTime.ToString("O"),
                ["previousAction"] = previous?.ToString("N") }), ct);

    private async Task<PublishingPostReceipt> InTransaction(Func<Task<PublishingPostReceipt>> work, CancellationToken ct)
    {
        var attempts = 0;
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempts++ > 0) db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var result = await work();
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return result;
        });
    }

    private sealed class Destination
    {
        public Guid Id { get; init; }
        public Guid ConnectionId { get; init; }
        public required string Provider { get; init; }
        public required string ProviderReference { get; init; }
        public required string DisplayName { get; init; }
        public required string Type { get; init; }
        public required string Capabilities { get; init; }
        public required string ConnectionCapabilities { get; init; }
        public bool Available { get; init; }
        public string? Format => Provider switch { "linkedin" or "x" => "publish_post", "meta" when Type == "facebook_page" => "publish_facebook_post",
            "meta" when Type == "instagram_professional" => "publish_instagram_media", _ => null };
        public bool Supports(string format) => Available && Declares(Capabilities, format) && Declares(ConnectionCapabilities, format);
        private static bool Declares(string json, string format)
        {
            try { using var doc = JsonDocument.Parse(json); return doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("actions", out var actions) && actions.ValueKind == JsonValueKind.Array &&
                actions.EnumerateArray().Any(a => a.ValueKind == JsonValueKind.String && a.GetString() == format); }
            catch (JsonException) { return false; }
        }
    }
}
