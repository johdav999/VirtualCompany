using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportCustomerArticles(VirtualCompanyDbContext db, IKnowledgeAccessPolicyEvaluator access,
    IAuditEventWriter audit) : ISupportCustomerArticles
{
    // A public answer is separately reviewed copy. Document text and download links are never projected.
    private IQueryable<CompanyKnowledgeDocument> Sources(Guid company) =>
        db.CompanyKnowledgeDocuments.IgnoreQueryFilters().AsNoTracking().Where(d => d.CompanyId == company &&
            d.SourceType == CompanyKnowledgeDocumentSourceType.Upload &&
            d.IngestionStatus == CompanyKnowledgeDocumentIngestionStatus.Processed &&
            d.IndexingStatus == CompanyKnowledgeDocumentIndexingStatus.Indexed && d.ActiveChunkCount > 0);

    private bool Visible(Guid company, CompanyKnowledgeDocument doc) =>
        access.CanAccess(new CompanyKnowledgeAccessContext(company, DataScopes: ["support", "knowledge"]), doc);

    public async Task<IReadOnlyList<SupportCustomerArticleView>> FindAsync(Guid companyId, string? search, CancellationToken ct)
    {
        if (search?.Length > 180) throw new ArgumentException("query_too_long");
        var query = from a in db.Set<SupportCustomerArticle>().IgnoreQueryFilters().AsNoTracking()
                    join d in Sources(companyId) on a.DocumentId equals d.Id
                    where a.CompanyId == companyId && a.SourceVersion == d.CurrentChunkSetVersion
                    select new { Article = a, Source = d };
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(x => x.Article.Question.ToLower().Contains(term) || x.Article.Answer.ToLower().Contains(term));
        }
        var rows = await query.OrderBy(x => x.Article.Question).ThenBy(x => x.Article.Id).Take(100).ToListAsync(ct);
        return rows.Where(x => Visible(companyId, x.Source)).Select(x => new SupportCustomerArticleView(x.Article.Id, x.Article.Question, x.Article.Answer)).ToArray();
    }

    public async Task<SupportCustomerArticleManagement> ManageAsync(Guid companyId, CancellationToken ct)
    {
        var documents = await Sources(companyId).OrderBy(x => x.Title).ToListAsync(ct);
        var sources = documents.Where(x => Visible(companyId, x)).Select(x => new SupportCustomerArticleSource(x.Id, x.Title)).ToArray();
        var articles = await db.Set<SupportCustomerArticle>().AsNoTracking().Where(a => a.CompanyId == companyId)
            .OrderBy(x => x.Question).Select(x => new SupportCustomerArticleView(x.Id, x.Question, x.Answer)).ToListAsync(ct);
        return new(sources, articles);
    }

    public async Task PublishAsync(Guid companyId, Guid actor, SupportCustomerArticleInput input, CancellationToken ct)
    {
        var doc = await Sources(companyId).SingleOrDefaultAsync(d => d.Id == input.DocumentId, ct);
        if (doc is null || !Visible(companyId, doc)) throw new KeyNotFoundException();
        var article = new SupportCustomerArticle(companyId, doc, input.Question, input.Answer);
        db.Add(article);
        await audit.WriteAsync(new(companyId, AuditActorTypes.Human, actor, "support.customer_article.published",
            "support_customer_article", article.Id.ToString("D"), AuditEventOutcomes.Succeeded, "A reviewed customer answer was published.",
            ["support", "knowledge"], Metadata: new Dictionary<string, string?> { ["documentId"] = doc.Id.ToString("D") }), ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task WithdrawAsync(Guid companyId, Guid actor, Guid articleId, CancellationToken ct)
    {
        var article = await db.Set<SupportCustomerArticle>().SingleOrDefaultAsync(a => a.CompanyId == companyId && a.Id == articleId, ct)
            ?? throw new KeyNotFoundException();
        db.Remove(article);
        await audit.WriteAsync(new(companyId, AuditActorTypes.Human, actor, "support.customer_article.withdrawn", "support_customer_article",
            article.Id.ToString("D"), AuditEventOutcomes.Succeeded, "A public customer answer was withdrawn.", ["support", "knowledge"]), ct);
        await db.SaveChangesAsync(ct);
    }
}
