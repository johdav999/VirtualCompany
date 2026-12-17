using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Application.Sales;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.ValueObjects;

namespace VirtualCompany.Infrastructure.Sales;

public sealed partial class MarketingOperationsService
{
    public async Task<MarketingCampaignDefaults> GetCampaignDefaultsAsync(Guid companyId, CancellationToken ct)
    {
        var company = await _db.Companies.AsNoTracking().Where(x => x.Id == companyId)
            .Select(x => new { x.Currency, x.Language, x.Timezone }).SingleAsync(ct);
        var now = DateTime.UtcNow;
        if (company.Timezone != null && TimeZoneInfo.TryFindSystemTimeZoneById(company.Timezone, out var zone))
            now = TimeZoneInfo.ConvertTimeFromUtc(now, zone);
        return new(company.Currency, company.Language, company.Timezone, DateOnly.FromDateTime(now),
            _catalog is null ? [] : await _catalog.ListAsync(companyId, ct));
    }

    public async Task<MarketingCampaignCreated> CreateCampaignAsync(Guid companyId, Guid userId, CreateMarketingCampaign input, CancellationToken ct)
    {
        if (_campaignDrafts == null) throw new InvalidOperationException("Campaign planning is unavailable.");
        if (companyId == Guid.Empty || userId == Guid.Empty || input.RequestId == Guid.Empty)
            throw new MarketingCampaignInputException("CampaignInvalidInput");
        var key = $"marketing-campaign:{companyId:N}:{userId:N}:{input.RequestId:N}";
        var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input)));
        async Task<MarketingCampaignCreated?> ReplayAsync()
        {
            var receipt = await _db.AuditEvents.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id && x.Action == "marketing.campaign.created", ct);
            if (receipt == null) return null;
            if (receipt.Metadata.GetValueOrDefault("requestHash") != fingerprint)
                throw new MarketingCampaignInputException("CampaignRequestChanged");
            return new(id, Guid.Parse(receipt.Metadata["briefId"]!));
        }
        var replay = await ReplayAsync();
        if (replay != null) return replay;

        static bool ValidText(string? value, int limit) => !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= limit;
        if (!ValidText(input.Name, 140) || !ValidText(input.Goal, 1000) || !ValidText(input.Audience, 1000) ||
            (!input.NoOfferRequired && !ValidText(input.Offer, 200)) || (input.NoOfferRequired && input.OfferingRevisionId.HasValue) || !ValidText(input.CallToAction, 500) || input.Target is <= 0 or > 1000000000 ||
            input.Target != decimal.Truncate(input.Target) || input.Budget is < 0 or > 999999999999m ||
            input.Metric is not ("inquiry" or "qualified_lead" or "sales_accepted_demo") ||
            input.Channel is not ("email" or "social" or "website"))
            throw new MarketingCampaignInputException("CampaignInvalidInput");
        if (input.Currency?.Trim() is not { Length: 3 } currency || !currency.All(char.IsAsciiLetter) ||
            !CommunicationLanguageTag.TryNormalize(input.Language, out var language) || string.IsNullOrWhiteSpace(language) ||
            string.IsNullOrWhiteSpace(input.TimeZone) || !TimeZoneInfo.TryFindSystemTimeZoneById(input.TimeZone, out var zone))
            throw new MarketingCampaignInputException("CampaignInvalidLocale");
        var localToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
        if (input.LaunchOn < localToday || input.Through < input.LaunchOn || input.Through == DateOnly.MaxValue)
            throw new MarketingCampaignInputException("CampaignInvalidDates");
        DateTime Midnight(DateOnly day)
        {
            var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(local)) throw new MarketingCampaignInputException("CampaignInvalidDates");
            return TimeZoneInfo.ConvertTimeToUtc(local, zone);
        }
        var start = Midnight(localToday);
        var launch = Midnight(input.LaunchOn);
        var end = Midnight(input.Through.AddDays(1));
        var existingEntries = _db.ChangeTracker.Entries().Select(x => x.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        try
        {
            return await _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                var previous = await ReplayAsync();
                if (previous != null) return previous;
                try
                {
                    return await WriteDraftAsync();
                }
                catch
                {
                    // Sales flushes its draft before the receipt. A rolled-back transaction still has tracked EF entities.
                    foreach (var entry in _db.ChangeTracker.Entries().Where(x => !existingEntries.Contains(x.Entity)).ToArray())
                        entry.State = EntityState.Detached;
                    throw;
                }
            });
        }
        catch (DbUpdateException)
        {
            // A simultaneous submission can win the campaign primary key.
            var winner = await ReplayAsync();
            if (winner == null) throw;
            return winner;
        }

        async Task<MarketingCampaignCreated> WriteDraftAsync()
        {
            await using var tx = await _db.Database.BeginTransactionAsync(ct);
            if (input.OfferingRevisionId is Guid revision &&
                await VirtualCompany.Infrastructure.Products.ProductCatalogService.ResolveAsync(_db, companyId, revision, ct,
                    channel: input.Channel) is not { IsAvailable: true })
                throw new MarketingCampaignInputException("CampaignOfferingUnavailable");
            var wording = input.NoOfferRequired ? (language.StartsWith("sv") ? "Inget erbjudande" : "No offer") : input.Offer.Trim();
            var campaign = await _campaignDrafts.CreateDraftAsync(new(companyId, userId, null, input.Name.Trim(),
                input.Goal.Trim(), CampaignTypes.LeadGeneration, "marketing_audience", input.Metric, input.Target, "count",
                end.AddTicks(-1), start, launch, end, end, zone.Id, input.Budget, currency, language, key,
                wording, input.OfferingRevisionId.HasValue ? "catalog" : "manager_brief",
                input.OfferingRevisionId?.ToString("D") ?? key, NoOfferRequired: input.NoOfferRequired,
                CampaignId: id, OfferingRevisionId: input.OfferingRevisionId), ct);
            var brief = new MarketingContentBrief(Guid.NewGuid(), companyId, input.Name.Trim(), input.Goal.Trim(),
                input.Audience.Trim(), input.Channel, language, "professional", input.CallToAction.Trim(), campaign.CampaignId, null,
                launch, userId, null, measurableObjective: input.Goal.Trim(), offer: wording,
                evidenceRequirementsJson: JsonSerializer.Serialize(new { campaignId = id, requestId = input.RequestId, input.OfferingRevisionId }));
            _db.Add(brief);
            _db.Add(new AuditEvent(id, companyId, AuditActorTypes.Human, userId, "marketing.campaign.created",
                "sales_campaign", id.ToString("D"), AuditEventOutcomes.Succeeded, metadata: new Dictionary<string, string?>
                { ["requestHash"] = fingerprint, ["briefId"] = brief.Id.ToString("D") }));
            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new MarketingCampaignCreated(id, brief.Id);
        }
    }
}
