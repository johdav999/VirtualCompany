using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Sales;

public sealed class MarketingVideoWorker(VirtualCompanyDbContext db, ICompanyContextAccessor context,
    IVideoProductionClient production, ICompanyDocumentStorage storage, IAuditEventWriter audit,
    IOptions<MarketingVideoOptions> configured)
{
    public async Task RunAsync(CancellationToken ct)
    {
        if (!configured.Value.Enabled) return;
        var now = DateTime.UtcNow;
        var work = await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.State != "ready" && x.State != "failed" && x.State != "cancelled" && x.State != "deleted" && x.NextPollUtc <= now &&
                (x.LeaseExpiresUtc == null || x.LeaseExpiresUtc < now))
            .OrderBy(x => x.NextPollUtc).Select(x => new { x.CompanyId, x.Id }).Take(10).ToListAsync(ct);
        foreach (var row in work) await ProcessAsync(row.CompanyId, row.Id, ct);
    }
    public async Task ProcessAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        context.SetCompanyId(companyId); db.ChangeTracker.Clear();
        var now = DateTime.UtcNow; var token = Guid.NewGuid();
        var rows = db.Set<MarketingVideoProduction>();
        var claimed = await rows.Where(x => x.CompanyId == companyId && x.Id == id && x.State != "ready" && x.State != "failed" && x.State != "cancelled" && x.State != "deleted" &&
            (x.LeaseExpiresUtc == null || x.LeaseExpiresUtc < now)).ExecuteUpdateAsync(s =>
                s.SetProperty(x => x.LeaseToken, token).SetProperty(x => x.LeaseExpiresUtc, now.AddMinutes(3)), ct);
        if (claimed == 0) return;
        var row = await rows.SingleAsync(x => x.CompanyId == companyId && x.Id == id, ct);
        try
        {
            if (row.CancelRequested && row.ExternalJobId is null && row.State == "queued") row.Cancel();
            else
            {
                if (row.ExternalJobId is null) { row.Submitting(); await db.SaveChangesAsync(ct); }
                var status = row.ExternalJobId is Guid external
                    ? await production.GetAsync(external, ct)
                    : await production.SubmitAsync(row.InputJson, $"vc-video:{companyId:N}:{id:N}", ct);
                row.Record(status.JobId, status.State, status.Progress, status.QaJson);
                // Persist the external reference before importing media or sending cancellation.
                await db.SaveChangesAsync(ct);
                var cancel = await rows.AsNoTracking().Where(x => x.CompanyId == companyId && x.Id == id).Select(x => x.CancelRequested).SingleAsync(ct);
                if (cancel)
                {
                    if (status.State is not ("succeeded" or "failed" or "cancelled")) await production.CancelAsync(status.JobId, ct);
                    if (status.State is "succeeded" or "failed" or "cancelled") row.Cancel();
                }
                else if (status.State == "succeeded") await ImportAsync(row, status, ct);
                else if (status.State == "failed") row.Fail(status.FailureCode ?? "production_failed",
                    string.IsNullOrWhiteSpace(status.FailureSummary)
                        ? $"Video production failed ({status.FailureCode ?? "production_failed"}). The renderer did not provide further details. Inspect the retained job before another paid attempt."
                        : status.FailureSummary);
                else if (status.State == "cancelled") row.Cancel();
            }
        }
        catch (DbUpdateConcurrencyException) { await ReleaseClaimAsync(companyId, id, token, ct); return; }
        catch (VideoProductionException e) when (!e.Transient) { row.Fail(e.Code, e.Message); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException || e is VideoProductionException { Transient: true })
        {
            if (ct.IsCancellationRequested) throw;
            row.Defer("service_unavailable", "Video production could not be reached. Reconciliation will retry with the same job identity.");
        }
        row.Release();
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { await ReleaseClaimAsync(companyId, id, token, ct); return; }
        if (row.State is "ready" or "failed" or "cancelled")
            await audit.WriteAsync(new(companyId, "system", null, "marketing.video.completed", "marketing_video", id.ToString(), row.State,
                "Video output remains an internal draft requiring human review.", CorrelationId: id.ToString()), ct);
    }
    private async Task ReleaseClaimAsync(Guid company, Guid id, Guid token, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await db.Set<MarketingVideoProduction>().Where(x => x.CompanyId == company && x.Id == id && x.LeaseToken == token)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LeaseToken, (Guid?)null).SetProperty(x => x.LeaseExpiresUtc, (DateTime?)null), ct);
    }
    private async Task ImportAsync(MarketingVideoProduction row, VideoProductionStatus status, CancellationToken ct)
    {
        if (!status.TechnicalQaPassed || status.Sha256?.Length != 64)
            throw new VideoProductionException("technical_qa", "The video did not provide successful technical checks and a checksum.");
        var content = await production.DownloadAsync(status.JobId, ct);
        var checksum = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        if (!checksum.Equals(status.Sha256, StringComparison.OrdinalIgnoreCase) || content.Length < 12 ||
            System.Text.Encoding.ASCII.GetString(content, 4, 4) != "ftyp")
            throw new VideoProductionException("checksum_mismatch", "Video integrity verification failed. No creative asset was published.");
        var existing = await db.MarketingCreativeAssets.SingleOrDefaultAsync(x => x.CompanyId == row.CompanyId && x.Id == row.Id, ct);
        if (existing is not null) { row.Ready(existing.Id, existing.Checksum); return; }
        var key = $"companies/{row.CompanyId:N}/marketing/video/{row.Id:N}.mp4";
        await using var stream = new MemoryStream(content, writable: false);
        var stored = await storage.WriteAsync(new(row.CompanyId, row.Id, key, $"video-{row.Id:N}.mp4", "video/mp4", stream), ct);
        var dimensions = row.Format switch { "portrait" => "720x1280", "landscape" => "1280x720", _ => "1080x1080" };
        var asset = new MarketingCreativeAsset(row.Id, row.CompanyId, row.BriefId, row.CampaignId, row.Title,
            "video/mp4", dimensions, row.Language, "VideoAIAgent production. Technical checks passed; human creative review required.",
            $"vc-video-v1:brief-v{row.BriefVersion}", status.JobId.ToString(), $"brief-v{row.BriefVersion}",
            "technical_checks_passed; human_review_required; safety_scan_pending", row.Title, stored.StorageKey, checksum,
            row.RequestedByUserId, $"video:{row.Id:N}", provenanceJson: JsonSerializer.Serialize(new {
                origin = "video_ai_agent", jobId = status.JobId, briefId = row.BriefId, briefVersion = row.BriefVersion,
                inputSha256 = row.InputHash, outputSha256 = checksum, technicalQaPassed = true, humanReviewRequired = true, shipReady = false }));
        if (row.ParentProductionId is Guid parentId)
        {
            var parent = await db.Set<MarketingVideoProduction>().AsNoTracking().SingleAsync(x => x.CompanyId == row.CompanyId && x.Id == parentId, ct);
            // Asset family/version matches the immutable video lineage.
            asset = new MarketingCreativeAsset(row.Id, row.CompanyId, row.BriefId, row.CampaignId, row.Title,
                "video/mp4", dimensions, row.Language, asset.GenerationSummary, asset.PromptVersion, asset.ProviderReference,
                asset.BrandProfileVersion, asset.SafetyResult, asset.AltText, asset.StorageReference, checksum,
                row.RequestedByUserId, asset.IdempotencyKey, row.FamilyId, row.VersionNumber,
                sourceAssetIdsJson: JsonSerializer.Serialize(new[] { parent.AssetId }), provenanceJson: asset.ProvenanceJson);
        }
        db.MarketingCreativeAssets.Add(asset);
        db.MarketingCreativeAssetScans.Add(new(Guid.NewGuid(), row.CompanyId, asset.Id, "unavailable", status.JobId.ToString(),
            "video-import-v1", "pending", "video_content_review_required", "{\"guidance\":\"Technical render checks do not replace content safety and human review.\"}", DateTime.UtcNow));
        row.Ready(asset.Id, checksum);
    }
}

public sealed class MarketingVideoBackgroundService(IServiceScopeFactory scopes, ILogger<MarketingVideoBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<MarketingVideoWorker>().RunAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception e) { logger.LogError(e, "Video production reconciliation failed; durable jobs remain recoverable."); }
            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }
}
