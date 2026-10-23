using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Sales;

public sealed class MarketingChannelActionApprovalTargetHandler : IApprovalTargetHandler
{
    private readonly VirtualCompanyDbContext _dbContext;
    private readonly MarketingVideoPublicationGuard _videoPublications;
    public MarketingChannelActionApprovalTargetHandler(VirtualCompanyDbContext dbContext, MarketingVideoPublicationGuard videoPublications)
    {
        _dbContext = dbContext;
        _videoPublications = videoPublications;
    }

    public async Task<bool> ExistsAsync(Guid companyId, Guid targetEntityId, CancellationToken cancellationToken) => await _dbContext.MarketingChannelActions.AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.Id == targetEntityId, cancellationToken);
    public async Task<object?> GetReviewMaterialAsync(ApprovalRequest approval, CancellationToken ct)
    {
        object? material = null;
        var action = await _dbContext.MarketingChannelActions.AsNoTracking().SingleAsync(x => x.CompanyId == approval.CompanyId && x.Id == approval.TargetEntityId, ct);
        material = new
        {
            action.MarketingChannelConnectionId,
            action.MarketingContentBriefId,
            action.ContentBriefVersion,
            action.DestinationReference,
            action.ActionType,
            action.PayloadJson,
            VideoEvidence = action.ActionType == MarketingVideoPublicationGuard.Action ? await VideoEvidenceAsync(approval.CompanyId, action.PayloadJson, ct) : null,
            action.ScheduledUtc
        };
        return material;
    }
    public async Task<ApprovalTargetReviewDetails> GetReviewDetailsAsync(ApprovalRequest approval, CancellationToken ct)
    {
        var action = await _dbContext.MarketingChannelActions.AsNoTracking().SingleAsync(x => x.CompanyId == approval.CompanyId && x.Id == approval.TargetEntityId, ct);
        if (action.ActionType != MarketingVideoPublicationGuard.Action) return new([], [], null);
        var payload = System.Text.Json.JsonSerializer.Deserialize<MarketingVideoPublicationPayload>(action.PayloadJson)!;
        return new([new("Destination", null, action.DestinationReference), new("Caption", null, payload.text),
            new("Publishing time", null, action.ScheduledUtc?.ToString("u") ?? "After approval"), new("Video SHA-256", null, payload.checksum)],
            [new("Review approved video", $"/marketing?companyId={approval.CompanyId:D}&section=Content&briefId={action.MarketingContentBriefId:D}")],
            "Separate publication approval. Changed video, brief, or safety evidence blocks uploading.");
    }
    private async Task<string> VideoEvidenceAsync(Guid company, string payload, CancellationToken ct)
    {
        try { return (await _videoPublications.ReadAsync(company, payload, ct)).Evidence; }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or IOException) { return "unavailable_or_changed"; }
    }
    public async Task<ApprovalTargetStateTransition?> ApplyDecisionAsync(ApprovalRequest approval, CancellationToken ct)
    {
        var action = await _dbContext.MarketingChannelActions.AsNoTracking().SingleAsync(x => x.CompanyId == approval.CompanyId && x.Id == approval.TargetEntityId, ct);
        if (action.ActionType == MarketingVideoPublicationGuard.Action && approval.Status == VirtualCompany.Domain.Enums.ApprovalRequestStatus.Approved &&
            await VideoEvidenceAsync(approval.CompanyId, action.PayloadJson, ct) == "unavailable_or_changed")
            throw new ApprovalValidationException(new Dictionary<string, string[]> { ["video"] = ["The approved video or safety evidence changed. Review the current version before publishing."] });
        return null;
    }
}
