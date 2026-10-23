using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Cockpit;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Sales;

public sealed class MarketingVideoApprovalTargetHandler(VirtualCompanyDbContext db, MarketingVideoReviewEvidence evidence,
    ITodayWorkspaceLensResolver access) : IApprovalTargetHandler
{
    public Task<bool> ExistsAsync(Guid company, Guid id, CancellationToken ct) =>
        db.Set<MarketingVideoProduction>().AnyAsync(x => x.CompanyId == company && x.Id == id, ct);
    private Task<MarketingVideoProduction> Row(Guid company, Guid id, CancellationToken ct) =>
        db.Set<MarketingVideoProduction>().SingleAsync(x => x.CompanyId == company && x.Id == id, ct);
    public async Task<bool> CanReadAsync(ApprovalRequest approval, CancellationToken ct) =>
        (await access.ResolveAsync(approval.CompanyId, TodayWorkspaceLenses.Marketing, ct)).AvailableLenses.Any(x => x.Lens == TodayWorkspaceLenses.Marketing);
    public async Task ValidateCreationAsync(Guid company, CreateApprovalRequestCommand command, Guid actor, CancellationToken ct)
    {
        var row = await Row(company, command.TargetEntityId, ct);
        if (command.RequestedByActorType != "user" || command.RequestedByActorId != actor || command.ApprovalType != "marketing_video_creative_review" ||
            command.RequiredRole != "manager" || command.RequiredUserId.HasValue || command.Steps is { Count: > 0 } ||
            command.ThresholdContext?.GetValueOrDefault("outputSha256")?.ToString() != row.OutputSha256 ||
            command.ThresholdContext?.GetValueOrDefault("reviewVersion")?.ToString() != row.ReviewVersion.ToString() ||
            row.ApprovalState is "pending" or "approved" || !(await evidence.ReadAsync(row, ct)).Eligible)
            throw new InvalidOperationException("Review the current completed video through its Marketing workspace before creating an approval.");
    }
    public async Task BindCreatedAsync(ApprovalRequest approval, CancellationToken ct) =>
        (await Row(approval.CompanyId, approval.TargetEntityId, ct)).BindApproval(approval.Id);
    public async Task<object?> GetReviewMaterialAsync(ApprovalRequest approval, CancellationToken ct) =>
        (await evidence.ReadAsync(await Row(approval.CompanyId, approval.TargetEntityId, ct), ct)).Hash;
    public async Task<ApprovalTargetReviewDetails> GetReviewDetailsAsync(ApprovalRequest approval, CancellationToken ct)
    {
        var row = await Row(approval.CompanyId, approval.TargetEntityId, ct);
        return new([new("Video version", null, row.VersionNumber.ToString()), new("SHA-256", null, row.OutputSha256)],
            [new("Review video and compare versions", $"/marketing?companyId={row.CompanyId}&section=Content&briefId={row.BriefId}")],
            "Creative approval only. Safety checks and publishing remain separate.");
    }
    public async Task<ApprovalTargetStateTransition?> ApplyDecisionAsync(ApprovalRequest approval, CancellationToken ct)
    {
        var row = await Row(approval.CompanyId, approval.TargetEntityId, ct);
        if (row.ApprovalRequestId != approval.Id) throw new InvalidOperationException("A newer review replaced this approval.");
        if (approval.Status == ApprovalRequestStatus.Pending) return null;
        var material = await evidence.ReadAsync(row, ct);
        var before = row.ApprovalState;
        if (approval.Status == ApprovalRequestStatus.Approved && !material.Eligible) throw new InvalidOperationException("The video or brief changed. A new review is required.");
        row.ReviewDecision(approval.Status.ToStorageValue(), approval.Steps.LastOrDefault(x => x.DecidedByUserId.HasValue)?.DecidedByUserId,
            approval.Status == ApprovalRequestStatus.Approved ? material.Hash : null);
        return new("marketing_video", row.Id.ToString(), before, row.ApprovalState, "marketing_video_productions");
    }
}
