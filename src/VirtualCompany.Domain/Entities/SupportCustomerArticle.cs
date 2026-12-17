namespace VirtualCompany.Domain.Entities;

public sealed class SupportCustomerArticle : ICompanyOwnedEntity
{
    private SupportCustomerArticle() { }
    public SupportCustomerArticle(Guid companyId, CompanyKnowledgeDocument document, string question, string answer)
    {
        if (companyId != document.CompanyId) throw new ArgumentException(nameof(document));
        Id = Guid.NewGuid();
        CompanyId = companyId;
        DocumentId = document.Id;
        SourceVersion = document.CurrentChunkSetVersion;
        Question = SupportEntityText.NormalizeRequired(question, nameof(question), 180);
        Answer = SupportEntityText.NormalizeRequired(answer, nameof(answer), 4000);
    }
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid DocumentId { get; private set; }
    public int SourceVersion { get; private set; }
    public string Question { get; private set; } = null!;
    public string Answer { get; private set; } = null!;
}
