using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Documents;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Documents;
using VirtualCompany.Infrastructure.Persistence;
using static VirtualCompany.Infrastructure.Companies.SharedAgentChatTurn;

namespace VirtualCompany.Infrastructure.Companies;

internal sealed class SharedAgentChatCatalogue(
    VirtualCompanyDbContext db, IKnowledgeAccessPolicyEvaluator access, IRemoteKnowledgeSourceAvailabilityGate remote)
{
    private const string CatalogueKey = "product-catalog";
    private const string GuidedSource = "guided-onboarding:" + CatalogueKey;
    private const string ImportedSource = DocumentOnboardingWriter.SourcePrefix + CatalogueKey;

    internal static readonly JsonObject SelectionSchema = JsonNode.Parse("""
        {
          "type":"object","additionalProperties":false,"required":["state","matches"],
          "properties":{
            "state":{"type":"string","enum":["ready"]},
            "matches":{"type":"array","items":{
              "type":"object","additionalProperties":false,"required":["id","title","availabilityExcerpt"],
              "properties":{"id":{"type":"string"},"title":{"type":"string","maxLength":240},
                "availabilityExcerpt":{"type":"string","maxLength":400}}
            }}
          }
        }
        """)!.AsObject();

    internal async Task<List<Record>> ReadAsync(Guid companyId, CancellationToken ct)
    {
        var catalogues = await db.CompanyKnowledgeDocuments.AsNoTracking().Where(document =>
            document.CompanyId == companyId && (document.SourceRef == ImportedSource || document.SourceRef == GuidedSource))
            .ToListAsync(ct);
        var records = new List<Record>();
        var audience = new CompanyKnowledgeAccessContext(companyId);
        var sources = new Dictionary<Guid, CompanyKnowledgeDocument?>();
        foreach (var catalogue in catalogues.Where(document => access.CanAccess(audience, document)))
        {
            if (catalogue.SourceRef == GuidedSource && IsCurrent(catalogue))
            {
                var baseline = ReadText(catalogue.Metadata.GetValueOrDefault("onboardingBaseMarkdown")) ?? catalogue.ExtractedText;
                AddGuidedRecords(records, catalogue, baseline);
            }

            if (catalogue.Metadata.GetValueOrDefault("onboardingEntries") is not JsonObject items)
                continue;
            foreach (var (id, value) in items)
            {
                if (value is not JsonObject item || ReadText(item["name"]) is not { Length: > 0 } title ||
                    item["sources"] is not JsonObject contributions)
                    continue;

                var evidence = new List<string>();
                foreach (var (sourceKey, contributionValue) in contributions)
                {
                    if (!Guid.TryParse(sourceKey, out var sourceId) || contributionValue is not JsonObject contribution ||
                        contribution["version"] is not JsonValue versionValue || !versionValue.TryGetValue<int>(out var version) ||
                        contribution["values"] is not JsonArray values)
                        continue;

                    if (!sources.TryGetValue(sourceId, out var source))
                    {
                        source = await ReadSourceAsync(audience, sourceId, ct);
                        sources.Add(sourceId, source);
                    }
                    if (source?.CurrentChunkSetVersion == version)
                        evidence.AddRange(values.Select(ReadText).OfType<string>());
                }
                if (evidence.Count > 0)
                    records.Add(new($"{catalogue.Id:N}/{id}", title, string.Join("\n", evidence.Distinct()), catalogue.Title));
            }
        }
        return records;
    }

    private async Task<CompanyKnowledgeDocument?> ReadSourceAsync(
        CompanyKnowledgeAccessContext audience, Guid sourceId, CancellationToken ct)
    {
        var source = await db.CompanyKnowledgeDocuments.AsNoTracking().SingleOrDefaultAsync(document =>
            document.CompanyId == audience.CompanyId && document.Id == sourceId, ct);
        if (source is null || !IsCurrent(source) || !access.CanAccess(audience, source))
            return null;
        if (source.SourceType == CompanyKnowledgeDocumentSourceType.Microsoft365Repository)
        {
            var available = await remote.CheckAsync(audience.CompanyId, sourceId, audience, ct);
            if (!available.IsAvailable || available.ReasonCode == "local_source")
                return null;
        }
        return source;
    }

    private static bool IsCurrent(CompanyKnowledgeDocument document) =>
        document.IngestionStatus == CompanyKnowledgeDocumentIngestionStatus.Processed &&
        document.IndexingStatus == CompanyKnowledgeDocumentIndexingStatus.Indexed;

    private static void AddGuidedRecords(List<Record> records, CompanyKnowledgeDocument catalogue, string? baseline)
    {
        // The guided-onboarding artifact stores a free-text product field under this heading.
        const string heading = "## Products and services";
        var start = baseline?.IndexOf(heading, StringComparison.Ordinal) ?? -1;
        if (baseline is null || start < 0)
            return;
        var field = baseline[(start + heading.Length)..].TrimStart();
        var end = field.IndexOf("\n## ", StringComparison.Ordinal);
        if (end >= 0)
            field = field[..end].TrimEnd();
        var lines = field.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var index = 0; index < lines.Length; index++)
            records.Add(new($"{catalogue.Id:N}/guided/{index}", null, lines[index], catalogue.Title));
    }

    internal sealed record Record(string Id, string? Title, string Evidence, string CatalogueTitle)
    {
        private string ProvidedEvidence => Evidence[..Math.Min(Evidence.Length, 2000)];

        internal AgentAiSource ToSource() => new(Id, "catalogue_record", Title ?? CatalogueTitle, ProvidedEvidence);

        internal string? GroundTitle(string? title)
        {
            if (Title is not null)
                return Title;
            return title is { Length: > 0 and <= 240 } && ProvidedEvidence.Contains(title, StringComparison.Ordinal) ? title : null;
        }

        internal string? GroundAvailability(string? excerpt) =>
            excerpt is { Length: > 0 and <= 400 } && ProvidedEvidence.Contains(excerpt, StringComparison.Ordinal) ? excerpt : null;
    }
}
