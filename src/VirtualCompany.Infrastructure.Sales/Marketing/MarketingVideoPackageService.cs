using System.Data;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

// An internal creative export. Publication and safety approval remain separate decisions.
public sealed class MarketingVideoPackageService(VirtualCompanyDbContext db, IMarketingVideoService videos,
    MarketingVideoReviewEvidence evidence, ICompanyDocumentStorage storage, IVideoProductionClient production, IAuditEventWriter audit) : IMarketingVideoPackageService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private const int Limit = 128 * 1024 * 1024;
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static (string Format, Guid Family)[] Members(MarketingVideoPackage p) => [("portrait", p.PortraitFamilyId), ("square", p.SquareFamilyId), ("landscape", p.LandscapeFamilyId)];
    private async Task<MarketingVideoPackage> Package(Guid company, Guid id, CancellationToken ct) =>
        await db.Set<MarketingVideoPackage>().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == company && x.Id == id, ct)
        ?? throw new KeyNotFoundException("Video package is unavailable.");
    private async Task<MarketingVideoProduction> Latest(Guid company, Guid family, CancellationToken ct) =>
        await db.Set<MarketingVideoProduction>().AsNoTracking().Where(x => x.CompanyId == company && x.FamilyId == family)
            .OrderByDescending(x => x.VersionNumber).FirstOrDefaultAsync(ct) ?? throw new InvalidOperationException("A package format is unavailable.");
    private async Task<bool> Approved(MarketingVideoProduction row, CancellationToken ct) => row.ApprovalState == "approved" &&
        (await evidence.ReadAsync(row, ct)) is { Eligible: true } material && material.Hash == row.ApprovedEvidenceHash;

    public async Task<IReadOnlyList<MarketingVideoPackageDto>> ListAsync(Guid companyId, Guid briefId, CancellationToken ct)
    {
        var packages = await db.Set<MarketingVideoPackage>().AsNoTracking().Where(x => x.CompanyId == companyId && x.BriefId == briefId && x.ArchivedUtc == null)
            .OrderByDescending(x => x.CreatedUtc).Take(20).ToListAsync(ct);
        var result = new List<MarketingVideoPackageDto>();
        foreach (var p in packages) result.Add(await Map(p, ct));
        return result;
    }
    private async Task<MarketingVideoPackageDto> Map(MarketingVideoPackage p, CancellationToken ct)
    {
        var formats = new List<MarketingVideoPackageFormat>();
        foreach (var (format, family) in Members(p))
        {
            var row = await Latest(p.CompanyId, family, ct);
            var approved = row.Format == format && await Approved(row, ct);
            formats.Add(new(format, MarketingVideoService.Map(row) with { IsLatest = true, IsApproved = approved,
                ApprovalState = row.ApprovalState == "approved" && !approved ? "stale" : row.ApprovalState }));
        }
        var exports = await db.Set<MarketingVideoPackageExport>().AsNoTracking().Where(x => x.CompanyId == p.CompanyId && x.PackageId == p.Id)
            .OrderByDescending(x => x.CreatedUtc).Select(x => new MarketingVideoPackageExportDto(x.Id, x.Sha256, x.Bytes, x.CreatedUtc, x.ManifestJson)).ToListAsync(ct);
        return new(p.Id, p.BriefId, p.BriefVersion, p.Title, p.PostText, p.CreatedUtc, formats, exports);
    }
    public async Task ArchiveAsync(Guid companyId, Guid userId, Guid packageId, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var package = await db.Set<MarketingVideoPackage>().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == packageId, ct)
                ?? throw new KeyNotFoundException("Video package is unavailable.");
            if (package.ArchivedUtc is not null) { await tx.CommitAsync(ct); return; }
            var families = Members(package).Select(x => x.Family).ToArray();
            // Persist cancellation with the archive. The worker reconciles uncertain submissions
            // and cancels remote jobs even while the package is hidden or the renderer is offline.
            await db.Set<MarketingVideoProduction>()
                .Where(x => x.CompanyId == companyId && families.Contains(x.FamilyId) && x.State != "ready" && x.State != "failed" && x.State != "cancelled")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.CancelRequested, true).SetProperty(x => x.NextPollUtc, DateTime.UtcNow), ct);
            package.Archive();
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new(companyId, "user", userId, "marketing.video_package.archived", "marketing_video_package", package.Id.ToString(), "archived",
                "Package removed from content; unfinished renders requested to cancel. History retained."), ct);
            await tx.CommitAsync(ct);
        });
    }
    public async Task<MarketingVideoPackageDto> CreateAsync(Guid companyId, Guid userId, Guid briefId, CreateMarketingVideoPackageRequest request, CancellationToken ct)
    {
        if (request.DurationSeconds is < 6 or > 30) throw new ArgumentException("Choose 6–30 seconds.");
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var brief = await db.MarketingContentBriefs.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == briefId, ct)
                ?? throw new KeyNotFoundException("Content brief is unavailable.");
            if (brief.Version != request.ExpectedBriefVersion) throw new InvalidOperationException("The brief changed. Refresh before creating a package.");
            var company = await db.Companies.AsNoTracking().SingleAsync(x => x.Id == companyId, ct);
            var logo = CompanyLogoImage.Embedded(company.Branding.LogoUrl);
            var frozen = JsonSerializer.Serialize(new { brandName = company.Name, logoSha256 = CompanyLogoImage.Checksum(logo), brief.Id, brief.Version, brief.Title, brief.Purpose, brief.KeyMessage, brief.CallToAction,
                brief.Audience, brief.Language, brief.Tone, brief.VisualDirection, brief.RequiredClaimsJson, brief.ProhibitedClaimsJson, brief.EvidenceRequirementsJson }, Json);
            var hash = Hash(Encoding.UTF8.GetBytes(frozen + "\n" + request.DurationSeconds));
            var existing = await db.Set<MarketingVideoPackage>().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.BriefId == briefId && x.BriefVersion == brief.Version && x.InputHash == hash, ct);
            if (existing is not null)
            {
                if (existing.ArchivedUtc is not null) throw new InvalidOperationException("This package was removed. Change the duration or revise the brief to create a new package.");
                await tx.CommitAsync(ct); return await Map(existing, ct);
            }
            var ids = new List<Guid>();
            foreach (var format in new[] { "portrait", "square", "landscape" })
                ids.Add((await videos.CreateAsync(companyId, userId, briefId, new(brief.Version, request.DurationSeconds, format, "template", false), ct)).FamilyId);
            var text = string.Join("\n\n", new[] { brief.KeyMessage, brief.CallToAction }.Where(x => !string.IsNullOrWhiteSpace(x)));
            if (text.Length > 4000) throw new ArgumentException("Suggested post text exceeds 4000 characters. Shorten the brief.");
            var package = new MarketingVideoPackage(Guid.NewGuid(), companyId, briefId, brief.Version, userId, brief.Title, frozen, text, hash, ids[0], ids[1], ids[2]);
            db.Set<MarketingVideoPackage>().Add(package);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new(companyId, "user", userId, "marketing.video_package.created", "marketing_video_package", package.Id.ToString(), "queued",
                "Three local format families from one frozen brief.", [$"marketing-content-brief:{briefId}:v{brief.Version}"]), ct);
            await tx.CommitAsync(ct);
            return await Map(package, ct);
        });
    }
    private async Task<List<MarketingVideoProduction>> Select(MarketingVideoPackage p, IReadOnlyList<MarketingVideoExportSelection> selections, CancellationToken ct)
    {
        if (selections is null || selections.Count is < 1 or > 3 || selections.Select(x => x.VideoId).Distinct().Count() != selections.Count)
            throw new ArgumentException("Select one to three distinct approved versions.");
        var rows = new List<MarketingVideoProduction>();
        foreach (var (format, family) in Members(p))
        {
            var row = await Latest(p.CompanyId, family, ct);
            var selection = selections.SingleOrDefault(x => x.VideoId == row.Id);
            if (selection is null) continue;
            if (row.BriefId != p.BriefId || row.BriefVersion != p.BriefVersion || row.Format != format || row.OutputSha256 != selection.ExpectedChecksum || !await Approved(row, ct))
                throw new InvalidOperationException("A selected version or approval changed. Refresh and review before exporting.");
            rows.Add(row);
        }
        if (rows.Count != selections.Count) throw new InvalidOperationException("A selected version is superseded or outside this package.");
        return rows;
    }
    public async Task<MarketingVideoPackageExportDto> ExportAsync(Guid companyId, Guid userId, Guid packageId, ExportMarketingVideoPackageRequest request, CancellationToken ct)
    {
        var p = await Package(companyId, packageId, ct);
        var selected = await Select(p, request.Videos, ct);
        var files = new Dictionary<string, byte[]>();
        var records = new List<ExportVersion>();
        long total = 0;
        foreach (var row in selected)
        {
            var asset = await db.MarketingCreativeAssets.AsNoTracking().SingleAsync(x => x.CompanyId == companyId && x.Id == row.AssetId, ct);
            await using var stream = await storage.OpenReadAsync(asset.StorageReference, ct);
            var bytes = await ReadBounded(stream, Limit - total, ct); total += bytes.Length;
            if (Hash(bytes) != row.OutputSha256) throw new InvalidOperationException("Video content changed. Review the current version.");
            if (row.ExternalJobId is not Guid job) throw new InvalidOperationException("The render job is unavailable for thumbnails.");
            VideoProductionThumbnail thumbnail;
            try { thumbnail = await production.DownloadThumbnailAsync(job, ct); }
            catch (Exception e) when (e is VideoProductionException or HttpRequestException || e is TaskCanceledException && !ct.IsCancellationRequested)
            { throw new InvalidOperationException("The local renderer could not provide a thumbnail. Check the service and retry."); }
            var jpg = thumbnail.Content;
            if (thumbnail.SourceSha256 != row.OutputSha256 || jpg.Length is < 4 or > 2097152 || jpg[0] != 255 || jpg[1] != 216 || jpg[^2] != 255 || jpg[^1] != 217)
                throw new InvalidOperationException("Thumbnail does not match the approved video.");
            total += jpg.Length; if (total > Limit) throw new InvalidOperationException("Package exceeds the 128 MiB local export limit.");
            var file = $"{row.Format}/video-v{row.VersionNumber}.mp4"; var image = $"{row.Format}/thumbnail-v{row.VersionNumber}.jpg";
            files.Add(file, bytes); files.Add(image, jpg);
            records.Add(new(row.Id, row.FamilyId, row.VersionNumber, row.Format, row.OutputSha256, file, image, Hash(jpg), row.ApprovalRequestId, row.ApprovedByUserId, row.ApprovedUtc, row.ApprovedEvidenceHash, row.QaJson));
        }
        var manifest = JsonSerializer.Serialize(new PackageManifest(1, p.Id, companyId, p.BriefId, p.BriefVersion, true, false, "Internal creative approval only. Publication and safety approval are separate.", records), Json);
        files.Add("manifest.json", Encoding.UTF8.GetBytes(manifest)); files.Add("brief.json", Encoding.UTF8.GetBytes(p.BriefJson)); files.Add("post-text.txt", Encoding.UTF8.GetBytes(p.PostText));
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true)) foreach (var (name, bytes) in files)
        { var entry = zip.CreateEntry(name, CompressionLevel.Fastest); using var content = entry.Open(); await content.WriteAsync(bytes, ct); }
        var archive = output.ToArray(); if (archive.Length > Limit) throw new InvalidOperationException("Package exceeds the local export limit.");
        var checksum = Hash(archive); var id = Guid.NewGuid(); var key = $"marketing/video-packages/{companyId:N}/{id:N}.zip";
        using var archiveStream = new MemoryStream(archive, false);
        var stored = await storage.WriteAsync(new(companyId, id, key, "campaign-package.zip", "application/zip", archiveStream), ct);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var current = await Select(p, request.Videos, ct);
            if (current.Any(x => !records.Any(v => v.VideoId == x.Id && v.ApprovalId == x.ApprovalRequestId && v.EvidenceHash == x.ApprovedEvidenceHash)))
                throw new InvalidOperationException("An approval changed during export. Refresh and export again.");
            var existing = await db.Set<MarketingVideoPackageExport>().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct);
            if (existing is not null) { await tx.CommitAsync(ct); return new MarketingVideoPackageExportDto(id, existing.Sha256, existing.Bytes, existing.CreatedUtc, existing.ManifestJson); }
            var row = new MarketingVideoPackageExport(id, companyId, p.Id, userId, manifest, checksum, stored.StorageKey, archive.Length);
            db.Set<MarketingVideoPackageExport>().Add(row); await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new(companyId, "user", userId, "marketing.video_package.exported", "marketing_video_package", p.Id.ToString(), "exported",
                "Internal approved versions exported locally.", [$"video-package-export:{id}"]), ct);
            await tx.CommitAsync(ct);
            return new MarketingVideoPackageExportDto(id, checksum, archive.Length, row.CreatedUtc, manifest);
        });
    }
    public async Task<Stream> OpenExportAsync(Guid companyId, Guid exportId, CancellationToken ct)
    {
        var row = await db.Set<MarketingVideoPackageExport>().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == exportId, ct)
            ?? throw new KeyNotFoundException("Export is unavailable.");
        var manifest = JsonSerializer.Deserialize<PackageManifest>(row.ManifestJson, Json) ?? throw new InvalidOperationException("Export manifest is unavailable.");
        var p = await Package(companyId, row.PackageId, ct);
        var selected = await Select(p, manifest.Versions.Select(x => new MarketingVideoExportSelection(x.VideoId, x.Sha256)).ToArray(), ct);
        if (selected.Any(x => !manifest.Versions.Any(v => v.VideoId == x.Id && v.ApprovalId == x.ApprovalRequestId && v.EvidenceHash == x.ApprovedEvidenceHash)))
            throw new InvalidOperationException("An export approval changed. Create a new export.");
        await using var stream = await storage.OpenReadAsync(row.StorageKey, ct);
        var bytes = await ReadBounded(stream, Limit, ct);
        if (Hash(bytes) != row.Sha256) throw new InvalidOperationException("Export content changed. Create a new export.");
        return new MemoryStream(bytes, false);
    }
    private static async Task<byte[]> ReadBounded(Stream stream, long limit, CancellationToken ct)
    {
        using var result = new MemoryStream(); var buffer = new byte[65536]; int count;
        while ((count = await stream.ReadAsync(buffer, ct)) > 0)
        { if (result.Length + count > limit) throw new InvalidOperationException("Package exceeds the local export limit."); await result.WriteAsync(buffer.AsMemory(0, count), ct); }
        return result.ToArray();
    }
    private sealed record PackageManifest(int SchemaVersion, Guid PackageId, Guid CompanyId, Guid BriefId, int BriefVersion, bool LocalOnly, bool ShipReady, string Notice, IReadOnlyList<ExportVersion> Versions);
    private sealed record ExportVersion(Guid VideoId, Guid FamilyId, int Version, string Format, string Sha256, string VideoFile, string ThumbnailFile, string ThumbnailSha256, Guid? ApprovalId, Guid? ApprovedBy, DateTime? ApprovedUtc, string? EvidenceHash, string QaJson);
}
