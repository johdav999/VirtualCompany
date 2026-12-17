using VirtualCompany.Shared.Contracts.Documents;

namespace VirtualCompany.Application.Documents;

public sealed record ClassifyOnboardingDocument(Guid CompanyId, Guid DocumentId, int Version, int FirstChunk, Guid UserId)
{
    public bool ApplyRecords { get; init; }
    public bool Automatic { get; init; }
    public bool IncludesMarketingStrategy { get; init; }
    public bool IncludesMarketingMarkdown { get; init; }
    public bool IncludesDepartmentKnowledge { get; init; }
    public const string Topic = "company.onboarding_document_classification";
}

public sealed record DocumentationSourceIndexed(Guid CompanyId, Guid DocumentId, int Version)
{
    public const string Topic = "company.documentation_source_indexed";
}

public interface IDocumentOnboardingService
{
    Task QueueAsync(Guid companyId, CancellationToken ct, Guid? refreshRunId = null);
    Task<DocumentOnboardingReport> ReadAsync(Guid companyId, string? section, CancellationToken ct);
    Task ProcessAsync(ClassifyOnboardingDocument request, CancellationToken ct);
    Task SourceIndexedAsync(DocumentationSourceIndexed source, CancellationToken ct);
    Task<DocumentationRefreshState> GetRefreshStateAsync(Guid companyId, CancellationToken ct, Guid? refreshRunId = null);
    Task<DocumentationRefreshProgress> GetRefreshProgressAsync(Guid companyId, Guid? refreshRunId, CancellationToken ct);
    Task SetRefreshModeAsync(Guid companyId, string mode, CancellationToken ct);
    Task RefreshThreadAsync(Guid companyId, Guid threadId, CancellationToken ct, Guid? refreshRunId = null);
}
