using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Marketing;
namespace VirtualCompany.Infrastructure.Sales;

public sealed record MarketingVideoPublicationPayload(Guid videoId, string checksum, string text);
public sealed class MarketingVideoPublicationGuard(VirtualCompanyDbContext db, MarketingVideoReviewEvidence evidence, ICompanyDocumentStorage storage)
{
    public const string Action = "publish_facebook_video";
    public async Task<(MarketingVideoProduction Video, byte[] Content, string Evidence)> ReadAsync(Guid company, string payload, CancellationToken ct)
    {
        MarketingVideoPublicationPayload input;
        try { input = JsonSerializer.Deserialize<MarketingVideoPublicationPayload>(payload) ?? throw new JsonException(); }
        catch (JsonException) { throw new InvalidOperationException("The video publication payload is invalid."); }
        var row = await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == company && x.Id == input.videoId, ct)
            ?? throw new KeyNotFoundException("The selected video is unavailable.");
        var material = await evidence.ReadAsync(row, ct);
        if (row.ApprovalState != "approved" || !material.Eligible || material.Hash != row.ApprovedEvidenceHash || row.OutputSha256 != input.checksum)
            throw new InvalidOperationException("Publishing requires the current approved video with unchanged picture, sound, and brief.");
        var scan = await db.MarketingCreativeAssetScans.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == company && x.MarketingCreativeAssetId == row.AssetId).OrderByDescending(x => x.ScannedUtc).FirstOrDefaultAsync(ct);
        if (scan is null || !scan.AllowsUse) throw new InvalidOperationException("Publishing is blocked until the authoritative asset safety scan passes. Rescan the video in Governed assets.");
        var asset = await db.MarketingCreativeAssets.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == company && x.Id == row.AssetId, ct);
        await using var source = await storage.OpenReadAsync(asset.StorageReference, ct);
        using var output = new MemoryStream(); var buffer = new byte[65536]; int n;
        while ((n = await source.ReadAsync(buffer, ct)) > 0)
        {
            if (output.Length + n > 128 * 1024 * 1024) throw new InvalidOperationException("The video exceeds the 128 MiB publishing limit.");
            await output.WriteAsync(buffer.AsMemory(0, n), ct);
        }
        var bytes = output.ToArray();
        if (Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() != input.checksum) throw new InvalidOperationException("The video bytes changed during review.");
        return (row, bytes, $"{material.Hash}:{scan.Id}:{scan.Result}");
    }
}

public sealed class MarketingVideoPublicationService(VirtualCompanyDbContext db, MarketingVideoPublicationGuard guard, IMarketingDeliveryService delivery, Microsoft.Extensions.Options.IOptions<MarketingChannelDeliveryOptions> settings, VirtualCompany.Application.Auditing.IAuditEventWriter audit) : IMarketingVideoPublicationService
{
    public async Task<MarketingChannelActionDto> ResumeAsync(Guid companyId, Guid userId, Guid actionId, CancellationToken ct)
    {
        var action = await db.MarketingChannelActions.SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == actionId && x.ActionType == MarketingVideoPublicationGuard.Action, ct)
            ?? throw new KeyNotFoundException("The video publication is unavailable.");
        if (action.Status == "queued") return (await delivery.ListActionsAsync(companyId, ct)).Single(x => x.Id == actionId);
        if (action.AttemptCount >= settings.Value.MaximumAttempts) throw new InvalidOperationException("The attempt limit is reached. This request cannot be resumed.");
        var approval = await db.Set<ApprovalRequest>().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == action.ApprovalRequestId &&
            x.TargetEntityType == "marketing_channel_action" && x.TargetEntityId == action.Id, ct);
        if (approval?.Status != VirtualCompany.Domain.Enums.ApprovalRequestStatus.Approved) throw new InvalidOperationException("Publishing approval is no longer current.");
        // Reuse the owning prepare policy to recheck connection, destination, capability and exact media.
        await delivery.PrepareActionAsync(companyId, new(action.MarketingChannelConnectionId, action.SalesCampaignId, action.MarketingContentBriefId,
            action.DestinationReference, action.ActionType, action.PayloadJson, action.ScheduledUtc, action.IdempotencyKey), ct);
        if (!await db.MarketingContentBriefs.AnyAsync(x => x.CompanyId == companyId && x.Id == action.MarketingContentBriefId &&
            x.Version == action.ContentBriefVersion && x.Status == MarketingStatuses.Approved, ct)) throw new InvalidOperationException("The content brief changed. Review the current publication.");
        action.ResumeAfterConnectionRepair();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new(companyId, "user", userId, "marketing.video.publication_resumed", "marketing_channel_action", actionId.ToString(), "queued",
            "Resume the same approved request after repairing its connection; retained attempt count and schedule.", CorrelationId: actionId.ToString()), ct);
        return (await delivery.ListActionsAsync(companyId, ct)).Single(x => x.Id == actionId);
    }
    public async Task<MarketingChannelActionDto> RequestAsync(Guid companyId, Guid userId, Guid videoId, PublishMarketingVideoRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Caption) || request.Caption.Length > 2200) throw new ArgumentException("Enter a caption of 1 to 2200 characters.");
        if (request.ScheduledUtc is { } at && (at.Kind != DateTimeKind.Utc || at <= DateTime.UtcNow || at > DateTime.UtcNow.AddYears(1)))
            throw new ArgumentException("Choose a future UTC publishing time within one year.");
        var payload = JsonSerializer.Serialize(new MarketingVideoPublicationPayload(videoId, request.ExpectedChecksum, request.Caption.Trim()));
        var checkedVideo = await guard.ReadAsync(companyId, payload, ct);
        var destination = await db.MarketingChannelDestinations.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId &&
            x.MarketingChannelConnectionId == request.ConnectionId && x.ProviderReference == request.DestinationReference && x.DestinationType == "facebook_page" && x.Status == "active", ct)
            ?? throw new InvalidOperationException("Select an active Facebook Page discovered through the Meta connection.");
        if (!await db.MarketingChannelConnections.AnyAsync(x => x.CompanyId == companyId && x.Id == request.ConnectionId && x.Provider == "meta", ct))
            throw new InvalidOperationException("Facebook video publishing requires a Meta connection.");
        if (!await db.MarketingContentBriefs.AnyAsync(x => x.CompanyId == companyId && x.Id == checkedVideo.Video.BriefId && x.Status == MarketingStatuses.Approved, ct))
            throw new InvalidOperationException("Approve the content brief before requesting publication.");
        var action = await delivery.PrepareActionAsync(companyId, new(request.ConnectionId, null, checkedVideo.Video.BriefId,
            destination.ProviderReference, MarketingVideoPublicationGuard.Action, payload, request.ScheduledUtc, $"video:{videoId:N}"), ct);
        if (action.Status == "proposed") return (await delivery.SubmitActionAsync(companyId, userId, action.Id, ct))!;
        return action;
    }
}
