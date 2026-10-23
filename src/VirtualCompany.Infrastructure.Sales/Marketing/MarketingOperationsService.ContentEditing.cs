using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

public sealed partial class MarketingOperationsService
{
    public Task<MarketingContentBriefDto?> UpdateContentBriefAsync(Guid companyId, Guid userId, Guid briefId,
        UpdateMarketingContentBriefRequest r, CancellationToken ct) => ContentTransactionAsync<MarketingContentBriefDto?>(async () =>
    {
        var brief = await _db.MarketingContentBriefs.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == briefId, ct);
        if (brief is null) return null;
        if (brief.Version != r.ExpectedVersion)
            throw new InvalidOperationException("This brief changed since you opened it. Reload the brief before saving; your edits have been kept.");
        var before = JsonSerializer.Serialize(Map(brief, []));
        var audit = new Dictionary<string, string?>
        {
            ["previousVersion"] = brief.Version.ToString(), ["previousChannel"] = brief.Channel,
            ["previousLanguage"] = brief.Language, ["previousTitle"] = brief.Title,
            ["previousAudience"] = brief.Audience[..Math.Min(brief.Audience.Length, 512)],
            ["beforeSha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(before)))
        };
        brief.Edit(r.Title, r.Purpose, r.Audience, r.Channel, r.Language, r.CallToAction,
            r.MeasurableObjective, r.FunnelStage, r.KeyMessage, r.Offer);
        var changed = await _db.MarketingContentBriefs.IgnoreQueryFilters()
            .Where(x => x.CompanyId == companyId && x.Id == briefId && x.Version == r.ExpectedVersion)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Title, brief.Title)
                .SetProperty(x => x.Purpose, brief.Purpose).SetProperty(x => x.Audience, brief.Audience)
                .SetProperty(x => x.Channel, brief.Channel).SetProperty(x => x.Language, brief.Language)
                .SetProperty(x => x.CallToAction, brief.CallToAction).SetProperty(x => x.MeasurableObjective, brief.MeasurableObjective)
                .SetProperty(x => x.FunnelStage, brief.FunnelStage).SetProperty(x => x.KeyMessage, brief.KeyMessage)
                .SetProperty(x => x.Offer, brief.Offer).SetProperty(x => x.Version, brief.Version)
                .SetProperty(x => x.Status, brief.Status).SetProperty(x => x.UpdatedUtc, brief.UpdatedUtc), ct);
        if (changed != 1) throw new InvalidOperationException("This brief changed. Reload before saving.");
        audit["briefVersion"] = brief.Version.ToString(); audit["channel"] = brief.Channel;
        audit["language"] = brief.Language; audit["title"] = brief.Title;
        audit["audience"] = brief.Audience[..Math.Min(brief.Audience.Length, 512)];
        audit["afterSha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Map(brief, [])))));
        _db.AuditEvents.Add(new AuditEvent(Guid.NewGuid(), companyId, "user", userId, "marketing.content.brief_edited",
            "marketing_content_brief", brief.Id.ToString("D"), brief.Status,
            "Brief edited. Existing videos retain their original brief version; new content review is required.",
            metadata: audit));
        var variants = await _db.MarketingContentVariants.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.MarketingContentBriefId == briefId).ToListAsync(ct);
        return Map(brief, variants.Select(Map).ToArray());
    }, ct);
}
