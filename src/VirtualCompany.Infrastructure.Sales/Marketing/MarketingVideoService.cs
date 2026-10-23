using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

public sealed partial class MarketingVideoService(VirtualCompanyDbContext db, ICompanyDocumentStorage storage,
    IAuditEventWriter audit, IOptions<MarketingVideoOptions> configured,
    VirtualCompany.Application.Approvals.IApprovalRequestService approvals, MarketingVideoReviewEvidence evidence,
    IVideoProductionClient production) : IMarketingVideoService
{
    public Task<IReadOnlyList<MarketingNarrationVoice>> VoicesAsync(string provider, CancellationToken ct)
    {
        if (!configured.Value.Enabled || !configured.Value.AllowAiProduction) throw new InvalidOperationException("AI production is disabled.");
        return production.VoicesAsync(provider, ct);
    }
    public MarketingVideoConfiguration Configuration() => new(configured.Value.Enabled, configured.Value.Enabled && configured.Value.AllowAiProduction);
    public async Task<IReadOnlyList<MarketingVideoDto>> ListAsync(Guid companyId, Guid briefId, CancellationToken ct)
    {
        var rows = await db.Set<MarketingVideoProduction>().AsNoTracking().Where(x => x.CompanyId == companyId && x.BriefId == briefId && x.State != "deleted")
            .OrderByDescending(x => x.CreatedUtc).Take(30).ToListAsync(ct);
        var result = new List<MarketingVideoDto>();
        foreach (var row in rows)
        {
            // Older failed rows retained only a generic summary. Read diagnostics without
            // resubmitting the job, so existing failures also show their actual cause.
            var failureSummary = row.FailureSummary;
            if (row.State == "failed" && row.ExternalJobId is Guid external &&
                (failureSummary?.StartsWith("Video production failed. Inspect", StringComparison.Ordinal) == true ||
                 failureSummary == "Production failed. The local job record and film log contain details."))
            {
                try { failureSummary = (await production.GetAsync(external, ct)).FailureSummary ?? failureSummary; }
                catch (Exception e) when (e is HttpRequestException or VideoProductionException or JsonException || e is TaskCanceledException && !ct.IsCancellationRequested) { }
            }
            var latest = !await db.Set<MarketingVideoProduction>().AnyAsync(x => x.CompanyId == companyId && x.ParentProductionId == row.Id, ct);
            var approved = row.ApprovalState == "approved" && latest && (await evidence.ReadAsync(row, ct)) is { Eligible: true } material && material.Hash == row.ApprovedEvidenceHash;
            result.Add(Map(row) with { FailureSummary = failureSummary, IsLatest = latest, IsApproved = approved,
                ApprovalState = row.ApprovalState == "approved" && !approved ? "stale" : row.ApprovalState });
        }
        return result;
    }
    public async Task<MarketingVideoDto> CreateAsync(Guid companyId, Guid userId, Guid briefId, CreateMarketingVideoRequest r, CancellationToken ct)
    {
        if (!configured.Value.Enabled) throw new InvalidOperationException("Video production is disabled. Enable MarketingVideo on the API host.");
        if (r.DurationSeconds is < 6 or > 30 || r.Format is not ("portrait" or "landscape" or "square") ||
            r.Workflow is not ("template" or "cinetic-ai") || r.Narration && r.Workflow != "cinetic-ai")
            throw new ArgumentException("Choose 6–30 seconds, a supported format and production mode. Narration requires AI production.");
        if (r.Workflow == "cinetic-ai" && !configured.Value.AllowAiProduction)
            throw new InvalidOperationException("Paid AI production is disabled for this installation.");
        if (r.MusicProvider is not ("cinetic" or "elevenlabs") || r.NarrationProvider is not ("openai" or "elevenlabs"))
            throw new ArgumentException("Choose a supported music and voice-over provider.");
        if (r.Workflow == "template" && (r.MusicProvider != "cinetic" || r.Narration || !string.IsNullOrWhiteSpace(r.VoiceoverScript)))
            throw new ArgumentException("Generated music and voice-over require AI production.");
        if (!r.Narration && !string.IsNullOrWhiteSpace(r.VoiceoverScript))
            throw new ArgumentException("Enable voice-over to use a spoken script.");
        if (r.VoiceoverScript?.Length > 2000)
            throw new ArgumentException("Voice-over script must be 2,000 characters or fewer.");
        if (r.Narration && MarketingVoiceoverTiming.Validate(r.VoiceoverScript, r.DurationSeconds) is string timingError)
            throw new ArgumentException(timingError);
        if (r.VoiceId is not null && (!r.Narration || string.IsNullOrWhiteSpace(r.VoiceId) ||
            !(await VoicesAsync(r.NarrationProvider, ct)).Any(v => v.Id == r.VoiceId)))
            throw new ArgumentException("Choose an available voice for the selected voice-over provider.");
        var brief = await db.MarketingContentBriefs.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == briefId, ct)
            ?? throw new KeyNotFoundException("Content brief is unavailable.");
        if (brief.Version != r.ExpectedBriefVersion) throw new InvalidOperationException("The brief changed. Reload it before creating a video.");
        if (brief.Status is not ("draft" or "submitted" or "approved")) throw new InvalidOperationException("This brief is not available for video production.");
        var company = await db.Companies.AsNoTracking().SingleAsync(x => x.Id == companyId, ct);
        var companyName = company.Name;
        var logo = r.Workflow == "template" ? CompanyLogoImage.Embedded(company.Branding.LogoUrl) : null;
        var brand = string.Join(" ", companyName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(4));
        if (brand.Length > 36) brand = brand[..36];
        // Freeze source context deterministically. No second LLM orchestration stack in VC.
        // The form may repeat the creative direction in Purpose and Key message.
        // Preserve all distinct text, but do not send an included passage twice.
        if (r.VideoPrompt is not null && (string.IsNullOrWhiteSpace(r.VideoPrompt) || r.VideoPrompt.Length > 2000))
            throw new ArgumentException("Video prompt must contain 1–2,000 characters.");
        var purpose = brief.Purpose.Trim();
        var message = brief.KeyMessage.Trim();
        var creativeDirection = message.Contains(purpose, StringComparison.Ordinal) ? message
            : purpose.Contains(message, StringComparison.Ordinal) ? purpose
            : $"{message}\n{purpose}";
        if (r.VideoPrompt is not null) creativeDirection = r.VideoPrompt.Trim();
        if (System.Text.RegularExpressions.Regex.IsMatch(creativeDirection,
            @"\b(?:4\s?k|3840\s*[x×]\s*2160|(?:live[ -]?action|cinematic|motion)\s+footage)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new ArgumentException("This brief requires 4K or motion footage. The current production modes use text or animated still images and cannot fulfill that requirement. A motion-video provider and the 4K footage finishing path must be connected before generating this brief. No paid render was started.");
        var direction = $"Title: {brief.Title}\nMessage: {creativeDirection}\nCall to action: {brief.CallToAction}\nAudience: {brief.Audience}\nLanguage: {brief.Language}; Tone: {brief.Tone}\nVisual direction: {brief.VisualDirection}\nRequired claims: {brief.RequiredClaimsJson}\nProhibited claims: {brief.ProhibitedClaimsJson}\nSupporting evidence: {brief.EvidenceRequirementsJson}\nUse only supplied facts; do not invent claims. Output is an internal draft requiring human review.";
        static string Caption(string? value, string fallback, int max, string name)
        {
            var text = (value ?? fallback).Trim();
            if (text.Length == 0 || text.Length > max || text.Any(char.IsControl))
                throw new ArgumentException($"{name} must contain 1–{max} printable characters.");
            return text;
        }
        var captions = new Dictionary<string, string> {
            ["title"] = Caption(r.Headline, brief.Title.Length <= 72 ? brief.Title : brand, 72, "Headline"),
            ["message"] = Caption(r.OnScreenMessage, brief.Title.Length <= 160 ? brief.Title : brand, 160, "On-screen message"),
            ["callToAction"] = Caption(r.OnScreenCallToAction, brief.CallToAction.Length <= 48 ? brief.CallToAction : "Learn more", 48, "On-screen call to action") };
        if (r.Narration && !string.IsNullOrWhiteSpace(r.VoiceoverScript))
        {
            // A dedicated voiceover table takes precedence over incidental labelled passages
            // in the creative brief in the renderer's existing narration contract.
            // Flatten the source context so earlier labelled scripts/tables remain context,
            // rather than becoming additional spoken segments alongside the operator's script.
            direction = System.Text.RegularExpressions.Regex.Replace(direction, @"\s+", " ");
            var script = System.Text.RegularExpressions.Regex.Replace(r.VoiceoverScript.Trim(), @"\s+", " ").Replace("|", @"\|");
            direction += $"\n| Voiceover |\n| --- |\n| {script} |";
        }
        if (direction.Length > 4000) throw new ArgumentException($"The combined video production brief is {direction.Length:N0} characters; the renderer limit is 4,000. This includes Purpose, Key message, audience, visual direction, claims, evidence, and production instructions. Shorten the combined content; the 2,000-character Purpose limit applies only to that field.");
        var input = new Dictionary<string, object?> { ["brief"] = direction, ["brandName"] = brand, ["durationSeconds"] = r.DurationSeconds,
            ["format"] = r.Format, ["palette"] = "ocean" };
        if (r.Workflow == "cinetic-ai") { input["workflow"] = r.Workflow; input["narration"] = r.Narration; input["narrationProvider"] = r.NarrationProvider; input["musicProvider"] = r.MusicProvider; }
        if (r.Narration && r.VoiceId is not null)
            input["narrationSettings"] = new { voiceId = r.VoiceId, tone = "neutral", speed = 1 };
        var payload = new Dictionary<string, object?> { ["workflow"] = r.Workflow, ["briefInput"] = input };
        if (r.Workflow == "template") payload["templateEdits"] = captions;
        if (logo is not null) payload["logoDataUrl"] = logo;
        var json = JsonSerializer.Serialize(payload);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
        var rows = db.Set<MarketingVideoProduction>();
        var existing = await rows.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.BriefId == briefId && x.BriefVersion == brief.Version && x.InputHash == hash, ct);
        if (existing?.State == "deleted") throw new InvalidOperationException("This video version was deleted. Change the production settings or brief to create a new version.");
        if (existing is not null) return Map(existing);
        var row = new MarketingVideoProduction(Guid.NewGuid(), companyId, userId, briefId, brief.Version, brief.SalesCampaignId,
            brief.Title, brief.Language, json, hash, r.DurationSeconds, r.Format, r.Workflow, r.Narration);
        rows.Add(row);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            existing = await rows.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.BriefId == briefId && x.BriefVersion == brief.Version && x.InputHash == hash, ct);
            if (existing is null) throw;
            return Map(existing);
        }
        await audit.WriteAsync(new(companyId, "user", userId, "marketing.video.requested", "marketing_video", row.Id.ToString(), "queued",
            "Create an internal video draft from the frozen content brief.", [$"marketing-content-brief:{briefId}:v{brief.Version}"], CorrelationId: row.Id.ToString()), ct);
        return Map(row);
    }
    public async Task<MarketingVideoDto?> CancelAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var row = await db.Set<MarketingVideoProduction>().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct);
        if (row is null) return null;
        if (row.State is "ready" or "failed" or "cancelled" or "deleted") throw new InvalidOperationException("Video production has already finished.");
        var changed = await db.Set<MarketingVideoProduction>().Where(x => x.CompanyId == companyId && x.Id == id && x.State != "ready" && x.State != "failed" && x.State != "cancelled")
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CancelRequested, true).SetProperty(x => x.NextPollUtc, DateTime.UtcNow), ct);
        if (changed == 0) throw new InvalidOperationException("Video production has already finished.");
        await audit.WriteAsync(new(companyId, "user", null, "marketing.video.cancel_requested", "marketing_video", id.ToString(), "queued"), ct);
        return Map(row) with { State = "cancelling" };
    }
    public async Task<Stream?> OpenVideoAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var row = await db.Set<MarketingVideoProduction>().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id && x.State == "ready", ct);
        if (row?.AssetId is not Guid assetId) return null;
        var asset = await db.MarketingCreativeAssets.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == assetId, ct);
        return asset is null ? null : await storage.OpenReadAsync(asset.StorageReference, ct);
    }
    internal static MarketingVideoDto Map(MarketingVideoProduction x) => new(x.Id, x.BriefId, x.BriefVersion, x.CampaignId, x.Title,
        x.CancelRequested && x.State is not ("ready" or "failed" or "cancelled") ? "cancelling" : x.State, x.Progress, x.FailureCode, x.FailureSummary,
        x.AssetId, x.DurationSeconds, x.Format, x.Workflow, x.Narration, x.QaJson, x.CreatedUtc, x.UpdatedUtc,
        x.FamilyId, x.VersionNumber, x.ParentProductionId, x.Feedback, x.OutputSha256, x.ApprovalState, x.ReviewVersion,
        x.ApprovalRequestId, x.ApprovedByUserId, x.ApprovedUtc);
}
