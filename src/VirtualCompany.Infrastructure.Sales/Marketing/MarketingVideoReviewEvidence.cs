using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Documents;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Sales;

public sealed record VideoReviewEvidence(string Hash, bool Eligible, string ActualChecksum);
public sealed class MarketingVideoReviewEvidence(VirtualCompanyDbContext db, ICompanyDocumentStorage storage)
{
    public async Task<VideoReviewEvidence> ReadAsync(MarketingVideoProduction row, CancellationToken ct)
    {
        var asset = await db.MarketingCreativeAssets.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == row.CompanyId && x.Id == row.AssetId, ct);
        var brief = await db.MarketingContentBriefs.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == row.CompanyId && x.Id == row.BriefId).Select(x => (int?)x.Version).SingleOrDefaultAsync(ct);
        var successor = await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == row.CompanyId && x.ParentProductionId == row.Id).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        var actual = "missing";
        if (asset is not null)
        {
            try
            {
                await using var stream = await storage.OpenReadAsync(asset.StorageReference, ct);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[65536]; int read; long total = 0;
                while ((read = await stream.ReadAsync(buffer, ct)) > 0)
                {
                    total += read;
                    if (total > 128 * 1024 * 1024) { actual = "oversized"; break; }
                    hash.AppendData(buffer, 0, read);
                }
                if (actual != "oversized") actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            }
            catch (IOException) { actual = "unavailable"; }
        }
        var json = JsonSerializer.Serialize(new { row.Id, row.CompanyId, row.FamilyId, row.VersionNumber, row.ParentProductionId,
            row.BriefId, row.BriefVersion, currentBriefVersion = brief, row.InputHash, row.InputJson, row.Feedback,
            row.OutputSha256, row.QaJson, row.AssetId, row.State, successor,
            assetChecksum = asset?.Checksum, assetVersion = asset?.Version, actual });
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
        return new(digest, row.State == "ready" && asset is not null && row.OutputSha256.Length == 64 &&
            row.OutputSha256 == actual && asset.Checksum == actual && brief == row.BriefVersion && successor is null, actual);
    }
}
