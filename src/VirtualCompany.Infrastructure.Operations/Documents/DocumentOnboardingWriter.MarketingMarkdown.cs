using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.ValueObjects;

namespace VirtualCompany.Infrastructure.Documents;

internal sealed partial class DocumentOnboardingWriter
{
    private async Task<Guid?> ApplyMarketingMarkdownAsync(Company company, CompanyMembership member,
        CompanyKnowledgeDocument source, DocumentOnboardingClassifier.Field field, CancellationToken ct)
    {
        var user = member.UserId!.Value;
        var id = RecordId(company.Id, field.Kind, $"{source.Id:N}:{field.Name}");
        switch (field.Kind)
        {
            case "marketing_strategy":
            case "marketing_segment":
                return await ApplyMarketingDraftAsync(company, member, source, field, ct);
            case "marketing_objective":
                if (!TryPeriod(Value(field, "Starts on / ends on"), out var start, out var end) ||
                    !TryObjective(field, out var metric, out var target, out var unit)) return null;
                var existingObjective = await db.MarketingObjectives.AsNoTracking().FirstOrDefaultAsync(x =>
                    x.CompanyId == company.Id && (x.Id == id || x.Name == field.Name && x.PeriodStartUtc == start && x.PeriodEndUtc == end), ct);
                if (existingObjective is not null) return existingObjective.Id;
                db.MarketingObjectives.Add(new(id, company.Id, field.Name, metric, target, unit, start, end, user));
                return id;
            case "marketing_plan":
                return await ApplyMarketingPlanAsync(company, source, field, id, user, ct);
            case "marketing_campaign":
                return await ApplyMarketingCampaignAsync(company, source, field, id, user, ct);
            case "marketing_brief":
                return await ApplyMarketingBriefAsync(company, source, field, user, ct);
            default:
                throw new InvalidOperationException("Unknown Markdown Marketing destination.");
        }
    }

    private async Task<Guid?> ApplyMarketingPlanAsync(Company company, CompanyKnowledgeDocument source,
        DocumentOnboardingClassifier.Field field, Guid id, Guid user, CancellationToken ct)
    {
        if (field.Value.Length > 4000 || !TryPeriod(Value(field, "Starts on / ends on"), out var start, out var end) ||
            Split(field, "Planned budget / currency") is not [var budgetText, var currency] || !IsCurrency(currency))
            return null;
        var existing = await db.MarketingPlans.AsNoTracking().FirstOrDefaultAsync(x =>
            x.CompanyId == company.Id && (x.Id == id || x.Name == field.Name && x.StartsUtc == start && x.EndsUtc == end), ct);
        if (existing is not null) return existing.Id;
        var rationale = string.Join(" · ", new[] { Value(field, "Primary audience"), Value(field, "Secondary audience") }
            .Where(x => !string.IsNullOrWhiteSpace(x)));
        db.MarketingPlans.Add(new(id, company.Id, field.Name, field.Value, start, end, Budget(budgetText), currency, user,
            idempotencyKey: $"document-onboarding:{id:N}", rationale: NullIfEmpty(rationale) ?? source.Title,
            evidenceReferencesJson: JsonSerializer.Serialize(new[] { MarketingSource(source, field) })));
        if (field.Detail.Length > 0)
        {
            var objective = db.MarketingObjectives.Local.FirstOrDefault(x => x.CompanyId == company.Id && x.Name == field.Detail)
                ?? await db.MarketingObjectives.AsNoTracking().FirstOrDefaultAsync(x =>
                    x.CompanyId == company.Id && x.Name == field.Detail && x.PeriodStartUtc == start && x.PeriodEndUtc == end, ct);
            if (objective is not null) db.MarketingPlanObjectives.Add(new(Guid.NewGuid(), company.Id, id, objective.Id));
        }
        return id;
    }

    private async Task<Guid?> ApplyMarketingCampaignAsync(Company company, CompanyKnowledgeDocument source,
        DocumentOnboardingClassifier.Field field, Guid id, Guid user, CancellationToken ct)
    {
        if (campaignDrafts is null ||
            Split(field, "Success metric / target count") is not [var metricText, var targetText] ||
            Split(field, "Channel / budget / currency") is not [var channel, var budgetText, var currency] ||
            Split(field, "Language / time zone") is not [var languageTag, var timeZone] ||
            !TryPeriod(Value(field, "Launch on / through"), out var localLaunch, out var localThrough) ||
            !IsCurrency(currency) || !TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone) ||
            !CommunicationLanguageTag.TryNormalize(languageTag, out var language) ||
            !TryLeadingNumber(targetText, out var count) || count > 1000000000 || count != decimal.Truncate(count)) return null;
        var metric = metricText.ToLowerInvariant().Replace(' ', '_');
        var offer = Value(field, "Offer");
        var cta = Value(field, "Call to action");
        if (metric is not ("inquiry" or "qualified_lead" or "sales_accepted_demo") ||
            channel.ToLowerInvariant() is not ("website" or "social" or "email") ||
            offer.Length is 0 or > 200 || cta.Length is 0 or > 500 || field.Detail.Length is 0 or > 1000 ||
            field.Value.Length > 1000 || localThrough.Date == DateTime.MaxValue.Date) return null;
        if (zone.IsInvalidTime(DateTime.SpecifyKind(localLaunch, DateTimeKind.Unspecified)) ||
            zone.IsInvalidTime(DateTime.SpecifyKind(localThrough.AddDays(1), DateTimeKind.Unspecified))) return null;
        var existing = await db.SalesCampaigns.AsNoTracking().FirstOrDefaultAsync(x =>
            x.CompanyId == company.Id && (x.Id == id || x.Name == field.Name), ct);
        if (existing is not null) return existing.Id;

        var launch = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localLaunch, DateTimeKind.Unspecified), zone);
        var end = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localThrough.AddDays(1), DateTimeKind.Unspecified), zone);
        var campaign = await campaignDrafts.CreateDraftAsync(new(company.Id, user, null, field.Name, field.Value,
            CampaignTypes.LeadGeneration, "marketing_audience", metric, count, "count", end.AddTicks(-1), launch, launch,
            end, end, zone.Id, Budget(budgetText), currency, language, $"document-onboarding:{id:N}",
            offer, "knowledge_document", source.Title, source.Id, CampaignId: id), ct);
        var briefId = RecordId(company.Id, "marketing_campaign_brief", id.ToString("N"));
        db.MarketingContentBriefs.Add(new(briefId, company.Id, field.Name, field.Value, field.Detail, channel, language!,
            "professional", cta, campaign.CampaignId, null, launch, user, null, measurableObjective: field.Value, offer: offer,
            evidenceRequirementsJson: JsonSerializer.Serialize(MarketingSource(source, field))));
        return campaign.CampaignId;
    }

    private async Task<Guid?> ApplyMarketingBriefAsync(Company company, CompanyKnowledgeDocument source,
        DocumentOnboardingClassifier.Field field, Guid user, CancellationToken ct)
    {
        var id = RecordId(company.Id, field.Kind, field.Name);
        if (Split(field, "Channel / language / funnel stage") is not [var channel, var languageTag, var stage] ||
            Split(field, "Offer / call to action") is not [var offer, var cta] ||
            !CommunicationLanguageTag.TryNormalize(languageTag, out var language)) return null;
        var purpose = Value(field, "Purpose");
        var objective = Value(field, "Measurable objective");
        if (field.Detail.Length is 0 or > 1000 || field.Value.Length > 2000 || purpose.Length is 0 or > 2000 ||
            objective.Length is 0 or > 1000 || offer.Length is 0 or > 2000 || cta.Length is 0 or > 500 ||
            channel.Length is 0 or > 40 || stage.ToLowerInvariant() is not ("awareness" or "consideration" or "conversion" or "retention"))
            return null;
        var existing = await db.MarketingContentBriefs.FirstOrDefaultAsync(x => x.CompanyId == company.Id &&
            (x.Id == id || x.Title == field.Name), ct);
        if (existing is not null)
        {
            if (existing.Id == id && existing.Status == MarketingStatuses.Draft && existing.Version == 1 && existing.CallToAction.Length == 0)
                existing.Edit(field.Name, purpose, field.Detail, channel, language!, cta, objective, stage, field.Value, offer);
            return existing.Id;
        }
        db.MarketingContentBriefs.Add(new(id, company.Id, field.Name, purpose, field.Detail, channel, language!,
            "professional", cta, null, null, null, user, null, measurableObjective: objective,
            funnelStage: stage, keyMessage: field.Value, offer: offer,
            evidenceRequirementsJson: JsonSerializer.Serialize(MarketingSource(source, field))));
        return id;
    }

    private static bool TryObjective(DocumentOnboardingClassifier.Field field, out string metric, out decimal target, out string unit)
    {
        metric = Value(field, "Measure");
        unit = Value(field, "Unit");
        if (!TryLeadingNumber(NullIfEmpty(Value(field, "Target")) ?? field.Value, out target)) return false;
        if (metric.Length > 0 && unit.Length > 0) return metric.Length <= 64 && unit.Length <= 40;
        var counted = Regex.Match(field.Value, @"^\d+(?:\.\d+)? +(?:[\w-]+ +){0,5}?(sessions|wishlists|visits)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!counted.Success) return false;
        unit = counted.Groups[1].Value.ToLowerInvariant();
        metric = unit switch { "sessions" => "first_sessions", "wishlists" => "net_wishlists", _ => "store_visits" };
        return true;
    }

    private static string Value(DocumentOnboardingClassifier.Field field, string label) =>
        field.MarketingFields?.GetValueOrDefault(label) ?? "";

    private static string[] Split(DocumentOnboardingClassifier.Field field, string label) =>
        Value(field, label).Split(" / ", StringSplitOptions.TrimEntries);

    private static bool TryPeriod(string input, out DateTime start, out DateTime end)
    {
        start = end = default;
        return input.Split(" / ", StringSplitOptions.TrimEntries) is [var first, var last] &&
            TryDate(first, out start) && TryDate(last, out end) && end > start;
    }

    private static bool TryDate(string input, out DateTime value) =>
        DateTime.TryParseExact(input[..Math.Min(10, input.Length)], "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out value);

    private static bool TryLeadingNumber(string input, out decimal value) =>
        decimal.TryParse(Regex.Match(input, @"^\d+(?:\.\d+)?(?=\s|$)").Value,
            NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && value > 0 && value <= 999999999999m;

    private static decimal? Budget(string input) => input == "0" ? 0 : TryLeadingNumber(input, out var value) ? value : null;
    private static bool IsCurrency(string input) => input.Length == 3 && input.All(char.IsAsciiLetterUpper);

    private static object MarketingSource(CompanyKnowledgeDocument source, DocumentOnboardingClassifier.Field field) => new
    {
        sourceType = "knowledge_document", documentId = source.Id, documentTitle = source.Title, sourceVersion = source.CurrentChunkSetVersion,
        chunkId = field.ChunkId, start = field.Start, length = field.Length
    };
}
