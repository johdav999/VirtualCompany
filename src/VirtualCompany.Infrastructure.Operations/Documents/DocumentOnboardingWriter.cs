using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Sales;
using VirtualCompany.Application.Documents;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared;

namespace VirtualCompany.Infrastructure.Documents;

// Each execution strategy attempt resolves a fresh writer and tenant-scoped DbContext.
internal sealed partial class DocumentOnboardingWriter(VirtualCompanyDbContext db, ICompanyDocumentStorage storage,
    IDocumentIngestionOrchestrator ingestion, IKnowledgeAccessPolicyEvaluator access, IRemoteKnowledgeSourceAvailabilityGate remote,
    ISalesPresentationPresetService presentations, IAuditEventWriter audit, ISalesCampaignDraftService? campaignDrafts = null)
{
    internal const string SourcePrefix = "document-onboarding:";
    private const string Entries = "onboardingEntries";
    private readonly HashSet<CompanyKnowledgeDocument> changedDocuments = [];

    internal async Task ApplyAsync(ClassifyOnboardingDocument job, Guid advisorId, Guid[] classifiedChunks,
        IReadOnlyList<DocumentOnboardingClassifier.Field> fields, CancellationToken ct)
    {
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        if (db.Database.IsSqlServer())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT [Id] FROM [companies] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={job.CompanyId}", ct);
        var company = await db.Companies.SingleAsync(x => x.Id == job.CompanyId, ct);
        var member = await db.CompanyMemberships.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == company.Id &&
            x.UserId == job.UserId && x.Status == CompanyMembershipStatus.Active, ct);
        if (member?.Role is not (CompanyMembershipRole.Owner or CompanyMembershipRole.Admin or CompanyMembershipRole.Manager))
            throw new UnauthorizedAccessException();
        var doc = await db.CompanyKnowledgeDocuments.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == company.Id &&
            x.Id == job.DocumentId && x.CurrentChunkSetVersion == job.Version && x.IngestionStatus == CompanyKnowledgeDocumentIngestionStatus.Processed &&
            x.IndexingStatus == CompanyKnowledgeDocumentIndexingStatus.Indexed, ct);
        if (doc is null) return;
        var actor = new CompanyKnowledgeAccessContext(company.Id, member.Id, job.UserId, member.Role.ToStorageValue());
        var advisor = actor with { AgentId = advisorId, DataScopes = ["knowledge"] };
        if (!access.CanAccess(actor, doc) || !access.CanAccess(advisor, doc) || !CanCopyToWorkspace(access, doc))
            throw new UnauthorizedAccessException();
        if (doc.SourceType == CompanyKnowledgeDocumentSourceType.Microsoft365Repository)
        {
            var availability = await remote.CheckAsync(company.Id, doc.Id, advisor, ct);
            if (!availability.IsAvailable || availability.ReasonCode == "local_source") throw new UnauthorizedAccessException();
        }
        var chunks = await db.CompanyKnowledgeChunks.Where(x => x.CompanyId == company.Id && x.DocumentId == doc.Id &&
            x.IsActive && x.ChunkSetVersion == job.Version && classifiedChunks.Contains(x.Id)).ToListAsync(ct);
        var annotation = DocumentOnboardingService.AnnotationFor(job);
        var pendingChunks = chunks.Where(x => !x.Metadata.ContainsKey(annotation)).ToArray();
        if (pendingChunks.Length == 0) return;
        var destinations = new HashSet<Guid>();
        foreach (var chunk in pendingChunks)
        {
            var applied = new JsonArray();
            var strategy = new JsonArray();
            var includesGeneral = !chunk.Metadata.ContainsKey(DocumentOnboardingClassifier.Annotation);
            foreach (var field in fields.Where(x => x.ChunkId == chunk.Id))
            {
                if (job.IncludesMarketingMarkdown || job.IncludesDepartmentKnowledge)
                {
                    var recordId = job.IncludesDepartmentKnowledge
                        ? await ApplyDepartmentKnowledgeAsync(company, doc, field, ct)
                        : await ApplyMarketingMarkdownAsync(company, member, doc, field, ct);
                    if (recordId is Guid imported)
                    {
                        destinations.Add(imported);
                        applied.Add(Destination(field, imported));
                    }
                    continue;
                }
                var isStrategy = DocumentOnboardingClassifier.IsStrategyKind(field.Kind);
                if (isStrategy ? !job.IncludesMarketingStrategy : !includesGeneral) continue;
                var target = isStrategy
                    ? await ApplyMarketingDraftAsync(company, member, doc, field, ct)
                    : await ApplyFieldAsync(company, member, doc, field, ct);
                if (target is null) continue;
                destinations.Add(target.Value);
                (isStrategy ? strategy : applied).Add(Destination(field, target.Value));
            }
            if (job.IncludesMarketingMarkdown || job.IncludesDepartmentKnowledge)
                chunk.Metadata[annotation] = applied;
            else
            {
                if (includesGeneral) chunk.Metadata[DocumentOnboardingClassifier.Annotation] = applied;
                if (job.IncludesMarketingStrategy) chunk.Metadata[DocumentOnboardingClassifier.StrategyAnnotation] = strategy;
            }
            db.Entry(chunk).Property(x => x.Metadata).IsModified = true;
        }

        if (job.Version > 1 && !job.IncludesMarketingMarkdown)
            await RemoveSupersededContributionsAsync(doc,
                job.IncludesDepartmentKnowledge ? annotation : DocumentOnboardingClassifier.Annotation, ct);

        var rescan = new List<CompanyKnowledgeDocument>();
        foreach (var output in changedDocuments)
            if (await WriteMarkdownAsync(output, ct)) rescan.Add(output);
        await db.SaveChangesAsync(ct);
        // Keep the scanner and normal indexing lifecycle for generated documents.
        foreach (var output in rescan) await ingestion.ProcessUploadedAsync(company.Id, output.Id, ct);
        await audit.WriteAsync(new(company.Id, job.Automatic ? AuditActorTypes.System : AuditActorTypes.Human,
            job.Automatic ? null : job.UserId, "company.document_onboarding.applied",
            "knowledge_document", doc.Id.ToString("D"), AuditEventOutcomes.Succeeded,
            DataSources: [doc.Id.ToString("D")], Metadata: new Dictionary<string, string?> {
                ["sourceVersion"] = job.Version.ToString(), ["firstChunk"] = job.FirstChunk.ToString(),
                ["trigger"] = job.Automatic ? "automatic" : "manual",
                ["destinationIds"] = string.Join(",", destinations.Order()) }), ct);
        if (tx is not null) await tx.CommitAsync(ct);
    }

    private static JsonObject Destination(DocumentOnboardingClassifier.Field field, Guid id) => new()
    {
        ["kind"] = field.Kind, ["id"] = id.ToString("D"),
        ["name"] = string.IsNullOrEmpty(field.Name) ? field.Value : field.Name,
        ["start"] = field.Start, ["length"] = field.Length
    };

    private async Task RemoveSupersededContributionsAsync(CompanyKnowledgeDocument source, string annotation, CancellationToken ct)
    {
        var currentChunks = await db.CompanyKnowledgeChunks.Where(x => x.CompanyId == source.CompanyId &&
            x.DocumentId == source.Id && x.ChunkSetVersion == source.CurrentChunkSetVersion && x.IsActive).ToListAsync(ct);
        if (currentChunks.Count != source.ActiveChunkCount || currentChunks.Any(x => !x.Metadata.ContainsKey(annotation))) return;

        var generated = await db.CompanyKnowledgeDocuments.Where(x => x.CompanyId == source.CompanyId && x.SourceRef != null &&
            (x.SourceRef.StartsWith(SourcePrefix) || x.SourceRef.StartsWith("guided-onboarding:"))).ToListAsync(ct);
        var sourceKey = source.Id.ToString("N");
        foreach (var output in generated)
        {
            if (output.Metadata.GetValueOrDefault(Entries) is not JsonObject items) continue;
            foreach (var entry in items.ToArray())
            {
                if (entry.Value?["sources"] is not JsonObject sources || sources[sourceKey] is not JsonObject contribution ||
                    contribution["version"]?.GetValue<int>() == source.CurrentChunkSetVersion) continue;
                sources.Remove(sourceKey);
                if (sources.Count == 0) items.Remove(entry.Key);
                changedDocuments.Add(output);
            }
        }
    }

    internal static bool CanCopyToWorkspace(IKnowledgeAccessPolicyEvaluator access, CompanyKnowledgeDocument doc) =>
        // An empty audience must pass without manager privileges, role, agent or data-scope grants.
        access.CanAccess(new(doc.CompanyId), doc);

    private async Task<Guid?> ApplyDepartmentKnowledgeAsync(Company company, CompanyKnowledgeDocument source,
        DocumentOnboardingClassifier.Field field, CancellationToken ct)
    {
        var swedish = (company.Language ?? company.Settings.Locale)?.StartsWith("sv", StringComparison.OrdinalIgnoreCase) == true;
        if (field.Kind == "sales_product")
            return await AddKnowledgeAsync(company, source, field with { Kind = "product" }, swedish, ct);
        if (field.Kind != "support_faq") throw new InvalidOperationException("Unknown department knowledge destination.");
        Guid? destination = null;
        foreach (var item in field.KnowledgeItems ?? [])
            destination = await AddKnowledgeAsync(company, source,
                field with { Kind = "support_answer", Name = item.Name, Value = item.Value }, swedish, ct);
        return destination;
    }

    private async Task<Guid?> ApplyFieldAsync(Company company, CompanyMembership member, CompanyKnowledgeDocument source,
        DocumentOnboardingClassifier.Field f, CancellationToken ct)
    {
        var isDeck = f.Kind == "presentation" && source.FileExtension.Equals(".pptx", StringComparison.OrdinalIgnoreCase);
        var identity = isDeck ? source.Id.ToString("D") : f.Name;
        var id = RecordId(company.Id, f.Kind, identity);
        var user = member.UserId!.Value;
        var swedish = company.Language?.StartsWith("sv", StringComparison.OrdinalIgnoreCase) == true;
        var unspecified = swedish ? "Ej angivet" : "Unspecified";
        var language = company.Language ?? "und";
        switch (f.Kind)
        {
            case "industry" or "business_type" or "currency" or "language" or "timezone" or "compliance_region":
                return FillProfile(company, f.Kind, f.Value) ? company.Id : null;
            case "company_overview":
            case "product":
            case "support_answer":
                return await AddKnowledgeAsync(company, source, f, swedish, ct);
            case "customer":
            case "supplier":
                if (!FinanceAccess.CanEdit(member.Role.ToStorageValue())) return null;
                var party = db.FinanceCounterparties.Local.FirstOrDefault(x => x.CompanyId == company.Id && x.Id == id)
                    ?? await db.FinanceCounterparties.FirstOrDefaultAsync(x => x.CompanyId == company.Id &&
                        x.CounterpartyType == f.Kind && (x.Id == id || x.Name == f.Name), ct);
                if (party is not null)
                {
                    if (party.MergedIntoCounterpartyId is Guid merged) return merged;
                    if (string.IsNullOrWhiteSpace(party.Email) && f.Detail.Length > 0)
                        party.UpdateMasterData(party.Name, party.CounterpartyType, f.Detail, party.PaymentTerms, party.TaxId,
                            party.CreditLimit, party.PreferredPaymentMethod, party.DefaultAccountMapping);
                    return party.Id;
                }
                db.FinanceCounterparties.Add(new(id, company.Id, f.Name, f.Kind, NullIfEmpty(f.Detail), NullIfEmpty(f.Value)));
                return id;
            case "presentation":
                var preset = db.SalesPresentationPresets.Local.FirstOrDefault(x => x.CompanyId == company.Id && x.Id == id)
                    ?? await db.SalesPresentationPresets.FirstOrDefaultAsync(x => x.CompanyId == company.Id && (x.Id == id || x.Name == f.Name), ct);
                if (preset is not null) return preset.Id;
                var now = DateTime.UtcNow;
                db.SalesPresentationPresets.Add(new(id, company.Id, f.Name, f.Value, user, now));
                var versionId = RecordId(company.Id, "preset_v1", identity);
                db.SalesPresentationPresetVersions.Add(new(versionId, company.Id, id, 1,
                    null, null, f.Value, NullIfEmpty(f.Detail) ?? unspecified, 15, null, "manual", language, true, false, false, null, now));
                if (isDeck)
                {
                    await db.SaveChangesAsync(ct);
                    await using var deck = await storage.OpenReadAsync(source.StorageKey, ct);
                    await presentations.ImportAssetAsync(company.Id, user, id, versionId,
                        new(source.OriginalFileName, "application/vnd.openxmlformats-officedocument.presentationml.presentation",
                            source.FileSizeBytes, deck), null, ct);
                }
                return id;
            case "marketing_brief":
                var brief = db.MarketingContentBriefs.Local.FirstOrDefault(x => x.CompanyId == company.Id && x.Id == id)
                    ?? await db.MarketingContentBriefs.FirstOrDefaultAsync(x => x.CompanyId == company.Id && (x.Id == id || x.Title == f.Name), ct);
                if (brief is not null) return brief.Id;
                db.MarketingContentBriefs.Add(new(id, company.Id, f.Name, f.Value, NullIfEmpty(f.Detail) ?? unspecified,
                    "other", language, unspecified, "", null, null, null, user, null, keyMessage: f.Value,
                    allowMissingCallToAction: true));
                return id;
            default: throw new InvalidOperationException("Unknown onboarding destination.");
        }
    }

    private bool FillProfile(Company company, string kind, string value)
    {
        if (!company.FillMissingOnboardingField(kind, value)) return false;
        db.Entry(company).Property(x => x.Settings).IsModified = true;
        return true;
    }

    private async Task<Guid> AddKnowledgeAsync(Company company, CompanyKnowledgeDocument source,
        DocumentOnboardingClassifier.Field field, bool sv, CancellationToken ct)
    {
        var (key, title) = field.Kind switch
        {
            "product" => ("product-catalog", sv ? "Produktkatalog" : "Product catalog"),
            "company_overview" => ("company-overview", sv ? "Företagsöversikt" : "Company overview"),
            _ => ("support-faq", sv ? "Vanliga supportfrågor" : "Support FAQ")
        };
        var id = RecordId(company.Id, key, "");
        var filename = key + ".md";
        var output = changedDocuments.FirstOrDefault(x => x.OriginalFileName == filename)
            ?? await db.CompanyKnowledgeDocuments.Where(x => x.CompanyId == company.Id && (x.Id == id ||
                (x.SourceRef != null && x.SourceRef.StartsWith("guided-onboarding:") && x.OriginalFileName == filename)))
                .OrderByDescending(x => x.Id == id).ThenByDescending(x => x.CreatedUtc).FirstOrDefaultAsync(ct);
        if (output is null)
        {
            output = new(id, company.Id, title, CompanyKnowledgeDocumentType.Reference, $"companies/{company.Id:N}/knowledge/{id:N}/{filename}",
                null, filename, "text/markdown", ".md", 1, new() { ["onboardingDocumentKey"] = key,
                    ["purpose"] = field.Kind == "support_answer" ? "customer_support" : "onboarding_foundation" },
                new(company.Id, "company"), SourcePrefix + key);
            db.CompanyKnowledgeDocuments.Add(output);
        }

        if (output.Metadata.GetValueOrDefault(Entries) is not JsonObject items)
        {
            items = new JsonObject();
            output.Metadata[Entries] = items;
            var baseline = output.ExtractedText;
            if (baseline is null && output.Id != id)
            {
                await using var existing = await storage.OpenReadAsync(output.StorageKey, ct);
                using var reader = new StreamReader(existing);
                baseline = await reader.ReadToEndAsync(ct);
            }
            output.Metadata["onboardingBaseMarkdown"] = baseline ?? $"# {output.Title}";
        }
        var identity = field.Kind == "company_overview" ? field.Value : field.Name;
        var itemKey = RecordId(company.Id, field.Kind, identity).ToString("N");
        if (items[itemKey] is not JsonObject item)
        {
            item = new JsonObject { ["name"] = field.Name, ["sources"] = new JsonObject() };
            items[itemKey] = item;
        }
        var sources = item["sources"]!.AsObject();
        var sourceKey = source.Id.ToString("N");
        if (sources[sourceKey] is not JsonObject contribution || contribution["version"]?.GetValue<int>() != source.CurrentChunkSetVersion)
        {
            contribution = new JsonObject { ["version"] = source.CurrentChunkSetVersion, ["values"] = new JsonArray() };
            sources[sourceKey] = contribution;
        }
        var values = contribution["values"]!.AsArray();
        if (values.Any(x => x!.GetValue<string>() == field.Value)) return output.Id;
        values.Add(field.Value);
        changedDocuments.Add(output);
        return output.Id;
    }

    private async Task<bool> WriteMarkdownAsync(CompanyKnowledgeDocument output, CancellationToken ct)
    {
        var body = new StringBuilder(output.Metadata["onboardingBaseMarkdown"]!.GetValue<string>().TrimEnd());
        foreach (var item in output.Metadata[Entries]!.AsObject().Select(x => x.Value!).OrderBy(x => x["name"]!.GetValue<string>(), StringComparer.Ordinal))
        {
            var name = item["name"]!.GetValue<string>();
            body.Append("\n\n");
            if (name.Length > 0) body.Append("## ").Append(name).Append("\n\n");
            var facts = item["sources"]!.AsObject().SelectMany(source => source.Value!["values"]!.AsArray())
                .Select(x => x!.GetValue<string>()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            body.AppendJoin("\n\n", facts);
        }
        var markdown = body.Append('\n').ToString();
        if (output.Metadata.GetValueOrDefault("extracted_text")?.GetValue<string>() == markdown) return false;
        var bytes = Encoding.UTF8.GetBytes(markdown);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        var key = $"companies/{output.CompanyId:N}/knowledge/{output.Id:N}/{hash}/{output.OriginalFileName}";
        await using var stream = new MemoryStream(bytes, writable: false);
        var stored = await storage.WriteAsync(new(output.CompanyId, output.Id, key, output.OriginalFileName, "text/markdown", stream), ct);
        output.ReplaceOnboardingMarkdown(stored.StorageKey, stored.StorageUrl, bytes.Length, markdown);
        return true;
    }

    private static Guid RecordId(Guid companyId, string kind, string name) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{companyId:N}:onboarding:{kind}:{name.Trim().ToUpperInvariant()}")).AsSpan(0, 16));
    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
