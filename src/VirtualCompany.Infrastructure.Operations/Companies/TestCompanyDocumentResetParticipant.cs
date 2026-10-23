using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Documents;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

public sealed class TestCompanyDocumentResetParticipant(VirtualCompanyDbContext db, ICompanyDocumentStorage storage) : ITestCompanyResetParticipant, ITestCompanyResetScopeContributor
{
    public string Key => "operations.synthetic-documents";
    public IReadOnlyCollection<Type> CoveredEntityTypes => [typeof(CompanyKnowledgeDocument)];
    public async Task<TestCompanyResetParticipantPreview> PreviewAsync(TestCompanyExecutionEnvelope e, CancellationToken ct)
    {
        var provenance = await db.TestCompanyRunRecords.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == e.CompanyId && x.RecordType == "company_knowledge_document" &&
            db.TestCompanyRuns.IgnoreQueryFilters().Any(r => r.CompanyId == e.CompanyId && r.Id == x.RunId && r.Kind == "population" && r.ExecutionGeneration == e.Generation && r.Status == "completed")).ToListAsync(ct);
        var docs = await db.CompanyKnowledgeDocuments.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == e.CompanyId).OrderBy(x => x.Id).ToListAsync(ct);
        var blockers = new List<string>();
        foreach (var d in docs)
        {
            var record = provenance.SingleOrDefault(x => x.RecordId == d.Id);
            if (record is null || d.SourceRef != "test-company-population:" + record.RunId ||
                !d.StorageKey.StartsWith($"companies/{e.CompanyId:N}/knowledge/{d.Id:N}/", StringComparison.Ordinal))
            { blockers.Add("unowned_document:" + d.Id); continue; }
            try
            {
                await using var input = await storage.OpenReadAsync(d.StorageKey, ct);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(input, ct));
                if (!string.Equals(hash, d.Metadata.GetValueOrDefault("contentHash")?.ToString(), StringComparison.OrdinalIgnoreCase)) blockers.Add("modified_fixture_document:" + d.Id);
            }
            catch (Exception ex) when (ex is IOException or KeyNotFoundException) { blockers.Add("fixture_document_unavailable:" + d.Id); }
        }
        if (docs.Count != provenance.Count) blockers.Add("document_provenance_mismatch");
        return new(Key, blockers.Count == 0, TestCompanyPopulationTemplateV1.Hash(TestCompanyResetInventory.Snapshot(db, typeof(CompanyKnowledgeDocument), docs)),
            docs.Select(x => "company_knowledge_document:" + x.Id).ToArray(),
            ["Original catalogue bytes remain at their immutable generation-qualified storage keys as retained reset/audit evidence; old application document records are retired."], blockers);
    }
    public async Task QuiesceAsync(TestCompanyExecutionEnvelope e, Guid id, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null || TestCompanyResetContext.Current != id ||
            !await db.TestCompanyProfiles.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == e.CompanyId && x.ActiveResetId == id && x.ExecutionGeneration == e.Generation && x.ExecutionLifecycle == "fenced", ct))
            throw new TestCompanyException("reset_document_grant_required", "Document removal requires this reset's fenced transaction.");
        var preview = await PreviewAsync(e, ct); if (!preview.Supported) throw new TestCompanyException("reset_documents_blocked", string.Join(", ", preview.Blockers));
    }
    public async Task RestoreAsync(TestCompanyExecutionEnvelope e, Guid id, string stage, CancellationToken ct)
    {
        if (stage != "retire_synthetic_documents") throw new TestCompanyException("reset_stage_unsupported", "Unsupported document reset stage.");
        await QuiesceAsync(e, id, ct);
        db.CompanyKnowledgeDocuments.RemoveRange(await db.CompanyKnowledgeDocuments.IgnoreQueryFilters().Where(x => x.CompanyId == e.CompanyId).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
    }
    public Task RecoverAsync(TestCompanyExecutionEnvelope e, Guid id, string stage, CancellationToken ct) => RestoreAsync(e, id, stage, ct);
}
