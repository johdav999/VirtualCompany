using System.Text.Json;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Documents;

internal sealed partial class DocumentOnboardingWriter
{
    private async Task<Guid?> ApplyMarketingDraftAsync(Company company, CompanyMembership member, CompanyKnowledgeDocument source,
        DocumentOnboardingClassifier.Field field, CancellationToken ct)
    {
        var structured = field.MarketingFields is not null;
        var id = RecordId(company.Id, field.Kind, $"{source.Id:N}:{source.CurrentChunkSetVersion}:{field.Name}");
        var user = member.UserId!.Value;
        var evidence = MarketingSource(source, field);
        var now = DateTime.UtcNow;
        if (field.Kind == "marketing_strategy")
        {
            if (field.Value.Length > 4000 || field.Detail.Length > 8000) return null;
            var existing = db.MarketingStrategies.Local.FirstOrDefault(x => x.CompanyId == company.Id && x.Id == id)
                ?? await db.MarketingStrategies.FirstOrDefaultAsync(x => x.CompanyId == company.Id && x.Id == id, ct);
            var swedish = (company.Language ?? company.Settings.Locale)?.StartsWith("sv", StringComparison.OrdinalIgnoreCase) == true;
            var hasDates = TryPeriod($"{Value(field, "Valid from")} / {Value(field, "Valid to")}", out var start, out var end);
            var gaps = new List<string>();
            if (!hasDates) gaps.Add(swedish ? "Bekräfta strategins giltighetsperiod." : "Confirm the strategy's validity period.");
            var missing = Value(field, "Missing evidence");
            if (missing.Length > 0) gaps.Add(missing);
            var targetVersions = Value(field, "Target segment versions");
            if (targetVersions.Length > 0) gaps.Add(swedish
                ? $"Välj godkända segmentversioner för strategin. {targetVersions}"
                : $"Select approved segment versions for the strategy. {targetVersions}");
            var sections = structured ? MarketingStrategySections(field) : JsonSerializer.Serialize(new { direction = field.Value });
            var businessContext = NullIfEmpty(field.Detail) ?? field.Value;
            var evidenceJson = JsonSerializer.Serialize(new[] { evidence });
            var gapsJson = JsonSerializer.Serialize(gaps);
            if (!hasDates) { start = now.Date; end = start.AddYears(1); }
            if (existing is not null)
            {
                if (structured && existing.Status == MarketingStrategicStatuses.Draft && existing.Version == 1 &&
                    existing.SectionsJson.StartsWith("{\"direction\":", StringComparison.Ordinal))
                    existing.Update(existing.Version, field.Name, field.Value, businessContext, start, end, sections, evidenceJson, gapsJson);
                return id;
            }
            db.MarketingStrategies.Add(new(id, company.Id, field.Name, field.Value, NullIfEmpty(field.Detail) ?? field.Value,
                start, end, user, sections, evidenceJson, gapsJson, $"document-onboarding:{id:N}"));
            return id;
        }

        if (structured)
            id = RecordId(company.Id, field.Kind, $"{source.Id:N}:{source.CurrentChunkSetVersion}:{field.Name}:markdown");
        if (field.Value.Length > 4000) return null;
        if (db.MarketingCustomerSegmentVersions.Local.Any(x => x.CompanyId == company.Id && x.Id == id) ||
            await db.MarketingCustomerSegmentVersions.AnyAsync(x => x.CompanyId == company.Id && x.Id == id, ct)) return id;

        var segment = db.MarketingCustomerSegments.Local.FirstOrDefault(x => x.CompanyId == company.Id &&
                string.Equals(x.Name, field.Name, StringComparison.OrdinalIgnoreCase)) ??
            await db.MarketingCustomerSegments.FirstOrDefaultAsync(x => x.CompanyId == company.Id && x.Name == field.Name, ct);
        if (segment?.IsArchived == true) return null;
        if (segment is null)
        {
            segment = new(RecordId(company.Id, "marketing_segment", field.Name), company.Id, field.Name, field.Value, user);
            db.MarketingCustomerSegments.Add(segment);
        }

        var savedVersion = await db.MarketingCustomerSegmentVersions.Where(x => x.CompanyId == company.Id &&
            x.MarketingCustomerSegmentId == segment.Id).MaxAsync(x => (int?)x.VersionNumber, ct) ?? 0;
        var latestVersion = db.MarketingCustomerSegmentVersions.Local.Where(x => x.CompanyId == company.Id &&
            x.MarketingCustomerSegmentId == segment.Id).Select(x => x.VersionNumber).DefaultIfEmpty(savedVersion).Max();
        var needs = string.IsNullOrEmpty(field.Detail) ? "[]" : JsonSerializer.Serialize(new[] { field.Detail });
        var criteria = Value(field, "Qualification criteria");
        var segmentEvidence = JsonSerializer.Serialize(new
        {
            documentDefinition = field.Value, sources = new[] { evidence },
            sizeMethod = Value(field, "Size method"), evidence = Value(field, "Evidence"),
            risks = Value(field, "Risks"), targetRationale = Value(field, "Target rationale")
        });
        var confidenceText = Value(field, "Confidence").Split(' ', 2)[0];
        var confidence = decimal.TryParse(confidenceText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) &&
            parsed is >= 0 and <= 1 ? parsed : 0;
        var scores = MarketingSegmentScores(Value(field, "Score dimensions"));
        // The document supplies review evidence. Actual target selection still requires the Marketing workflow.
        db.MarketingCustomerSegmentVersions.Add(new(id, company.Id, segment.Id, Math.Max(savedVersion, latestVersion) + 1,
            criteria.Length == 0 ? "{}" : JsonSerializer.Serialize(new { qualification = criteria }), needs,
            MarketingList(field, "Behaviors"), MarketingList(field, "Channel presence"), MarketingList(field, "Price sensitivity"),
            null, null, "unknown", confidence, MarketingList(field, "Economics"), scores, 0,
            segmentEvidence, now, user, $"document-onboarding:{id:N}"));
        return id;
    }

    private static string MarketingList(DocumentOnboardingClassifier.Field field, string label) =>
        Value(field, label) is { Length: > 0 } value ? JsonSerializer.Serialize(new[] { value }) : "[]";

    private static string MarketingSegmentScores(string text)
    {
        string[] fields = ["sizeGrowth", "needIntensity", "productFit", "differentiation", "reachability",
            "priceValueFit", "economics", "evidenceQuality", "risk"];
        var result = new Dictionary<string, int>();
        foreach (var field in fields)
        {
            var matches = Regex.Matches(text, $@"\b{field}\s+([0-9]{{1,3}})\b", RegexOptions.CultureInvariant);
            if (matches.Count == 1 && int.TryParse(matches[0].Groups[1].Value, out var value) && value <= 100)
                result[field] = value;
        }
        return result.Count == fields.Length ? JsonSerializer.Serialize(result) : "[]";
    }

    private static string MarketingStrategySections(DocumentOnboardingClassifier.Field field)
    {
        (string Label, string Key)[] keys =
        [
            ("Strategic objectives", "objectives"), ("Market situation", "market_situation"),
            ("Segmentation framework", "segmentation"), ("Targeting rationale", "targeting_rationale"),
            ("Positioning", "positioning"), ("Value proposition", "value_proposition"),
            ("Differentiation", "differentiation"), ("Product strategy", "product"),
            ("Pricing strategy", "price"), ("Place and distribution", "place"), ("Promotion strategy", "promotion"),
            ("Brand and messaging", "brand_messaging"), ("Customer journey", "customer_journey"),
            ("Sales alignment", "sales_alignment"), ("Competitive analysis", "competitive_analysis"),
            ("SWOT and Five Forces", "swot_and_five_forces"), ("Implementation roadmap", "implementation_roadmap"),
            ("Budget and resources", "budget_resources"), ("Governance and review cadence", "governance"),
            ("Success metrics", "success_metrics"), ("Risks and assumptions", "risks")
        ];
        return JsonSerializer.Serialize(keys.Select(item => (item.Key, Text: Value(field, item.Label)))
            .Where(item => item.Text.Length is > 0 and <= 8000).ToDictionary(item => item.Key, item => item.Text));
    }
}
