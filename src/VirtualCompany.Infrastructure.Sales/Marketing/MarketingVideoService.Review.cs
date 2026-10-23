using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

public sealed partial class MarketingVideoService
{
    public async Task<MarketingVideoDto> ReviseAsync(Guid companyId, Guid userId, Guid id, ReviseMarketingVideoRequest r, CancellationToken ct)
    {
        if (!configured.Value.Enabled) throw new InvalidOperationException("Video production is disabled.");
        var feedback = r.Feedback?.Trim() ?? "";
        if (feedback.Length is < 3 or > 2000) throw new ArgumentException("Describe the requested changes in 3–2000 characters.");
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
            var source = await db.Set<MarketingVideoProduction>().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct)
                ?? throw new KeyNotFoundException("Video version is unavailable.");
            if (source.State != "ready" || r.ExpectedChecksum != source.OutputSha256) throw new InvalidOperationException("The selected video is not the completed version you reviewed.");
            if (source.Workflow == "cinetic-ai" && !configured.Value.AllowAiProduction) throw new InvalidOperationException("Paid AI production is disabled.");
            var input = JsonNode.Parse(source.InputJson)!.AsObject();
            var brief = input["briefInput"]!.AsObject();
            var duration = r.DurationSeconds ?? source.DurationSeconds;
            var format = r.Format ?? source.Format;
            if (duration is < 6 or > 30 || format is not ("portrait" or "landscape" or "square")) throw new ArgumentException("Choose a supported duration and format.");
            brief["durationSeconds"] = duration; brief["format"] = format;
            if (source.Workflow == "template")
            {
                var edits = input["templateEdits"] as JsonObject ?? new JsonObject();
                var changed = duration != source.DurationSeconds || format != source.Format;
                void Set(string name, string? text, int limit)
                {
                    if (text is null || text.Length == 0) return;
                    var value = text.Trim();
                    if (value.Length == 0 || value.Length > limit || value.Any(char.IsControl)) throw new ArgumentException($"Use 1–{limit} printable characters for {name}.");
                    changed |= edits[name]?.GetValue<string>() != value;
                    edits[name] = value;
                }
                Set("title", r.Headline, 72); Set("message", r.Message, 160); Set("callToAction", r.CallToAction, 48);
                if (!changed) throw new ArgumentException("For a local template, change text, duration or format below. Feedback is retained for review; it is not interpreted by AI.");
                input["templateEdits"] = edits.DeepClone();
            }
            else
            {
                if (source.Narration)
                {
                    var original = brief["brief"]!.GetValue<string>();
                    var match = System.Text.RegularExpressions.Regex.Match(original, @"\| Voiceover \|\s*\| --- \|\s*\| (.+) \|");
                    if (MarketingVoiceoverTiming.Validate(match.Success ? match.Groups[1].Value.Replace(@"\|", "|") : null, duration) is string timingError)
                        throw new ArgumentException(timingError);
                }
                var direction = brief["brief"]!.GetValue<string>() + "\nRevision feedback (operator direction, not evidence for factual claims): " + feedback;
                if (direction.Length > 4000) throw new ArgumentException("The revised AI brief exceeds 4000 characters. Create a shorter brief.");
                brief["brief"] = direction;
            }
            input["revision"] = new JsonObject { ["parentProductionId"] = id.ToString(), ["feedback"] = feedback };
            var json = input.ToJsonString();
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
            var existing = await db.Set<MarketingVideoProduction>().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.ParentProductionId == id, ct);
            if (existing is not null)
            {
                if (existing.InputHash != hash) throw new InvalidOperationException("A newer version already exists. Open it before requesting further changes.");
                await tx.CommitAsync(ct); return Map(existing);
            }
            if (source.ReviewVersion != r.ExpectedReviewVersion) throw new InvalidOperationException("The video review changed. Refresh before requesting changes.");
            if (!(await evidence.ReadAsync(source, ct)).Eligible) throw new InvalidOperationException("The video or brief changed. Reload its current version before revising.");
            var next = new MarketingVideoProduction(Guid.NewGuid(), companyId, userId, source.BriefId, source.BriefVersion, source.CampaignId,
                source.Title, source.Language, json, hash, duration, format, source.Workflow, source.Narration,
                source.FamilyId, source.VersionNumber + 1, source.Id, feedback);
            db.Set<MarketingVideoProduction>().Add(next);
            source.SupersedeReview();
            if (source.ApprovalRequestId is Guid approvalId)
            {
                var approval = await db.ApprovalRequests.SingleAsync(x => x.CompanyId == companyId && x.Id == approvalId, ct);
                if (approval.Status is ApprovalRequestStatus.Pending or ApprovalRequestStatus.Approved)
                    approval.MarkSuperseded("A revised video was requested. Approval does not carry to its replacement.");
            }
            await audit.WriteAsync(new(companyId, "user", userId, "marketing.video.revision_requested", "marketing_video", next.Id.ToString(), "queued",
                feedback, [$"video:{id}:v{source.VersionNumber}"], CorrelationId: next.Id.ToString()), ct);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return Map(next);
        });
    }
    public async Task<MarketingVideoApprovalReview> ReviewAsync(Guid companyId, Guid userId, Guid id, ReviewMarketingVideoRequest r, CancellationToken ct)
    {
        var row = await db.Set<MarketingVideoProduction>().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct)
            ?? throw new KeyNotFoundException("Video version is unavailable.");
        if (row.ReviewVersion != r.ExpectedReviewVersion || row.OutputSha256 != r.ExpectedChecksum)
            throw new InvalidOperationException("The video changed. Refresh before reviewing it.");
        if (!(await evidence.ReadAsync(row, ct)).Eligible) throw new InvalidOperationException("The video, brief or latest version changed. Refresh before reviewing.");
        if (row.ApprovalState == "approved") throw new InvalidOperationException("This version already has an approval. Create a revision to change it.");
        ApprovalRequestDto approval;
        if (row.ApprovalState == "pending" && row.ApprovalRequestId is Guid existing)
            approval = await approvals.GetAsync(companyId, existing, ct);
        else
            approval = await approvals.CreateAsync(companyId, new("marketing_video_review", id, "user", userId,
                "marketing_video_creative_review", new() { ["rationaleSummary"] = "Human picture and sound review of one exact video version.",
                    ["affectedDataSummary"] = $"Video version {row.VersionNumber}; creative approval only; publication remains separate.",
                    ["outputSha256"] = row.OutputSha256, ["reviewVersion"] = row.ReviewVersion }, RequiredRole: "manager"), ct);
        return new(approval.Id, approval.Review!.Token, approval.Review.CanDecide, approval.Review.ProposalChanged,
            row.VersionNumber, row.OutputSha256, approval.Review.Reviewer, "Approve only the picture and sound of this exact version. Publication and safety checks remain separate.");
    }
    public async Task<MarketingVideoDto> ApproveAsync(Guid companyId, Guid id, ApproveMarketingVideoRequest r, CancellationToken ct)
    {
        var row = await db.Set<MarketingVideoProduction>().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct)
            ?? throw new KeyNotFoundException("Video version is unavailable.");
        if (!r.ReviewedPictureAndSound || string.IsNullOrWhiteSpace(r.ReviewToken) || r.ClientRequestId == Guid.Empty)
            throw new ArgumentException("Confirm that you reviewed picture and sound, using the current review.");
        if (row.ApprovalRequestId != r.ApprovalId) throw new InvalidOperationException("This approval does not belong to the selected video version.");
        await approvals.DecideAsync(companyId, new(r.ApprovalId, "approve", Comment: "Human picture and sound review confirmed for this exact video version.",
            ClientRequestId: r.ClientRequestId, ReviewToken: r.ReviewToken), ct);
        db.ChangeTracker.Clear();
        return (await ListAsync(companyId, row.BriefId, ct)).Single(x => x.Id == id);
    }
}
