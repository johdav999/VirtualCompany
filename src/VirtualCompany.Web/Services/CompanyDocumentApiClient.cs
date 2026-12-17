using System.Net.Http.Json;
using VirtualCompany.Shared.Contracts.Documents;
using VirtualCompany.Application.Documents;

namespace VirtualCompany.Web.Services;
public sealed class CompanyDocumentApiClient(ICompanyApiTransport transport, bool offline)
{
    public Task<DocumentationRefreshState> GetDocumentationRefreshAsync(Guid companyId, CancellationToken ct = default, Guid? runId = null) =>
        DocumentationRefreshAsync<DocumentationRefreshState>(companyId, HttpMethod.Get, RunQuery(runId), null, ct);

    public Task<DocumentationRefreshProgress> GetDocumentationProgressAsync(Guid companyId, Guid? runId, CancellationToken ct = default) =>
        DocumentationRefreshAsync<DocumentationRefreshProgress>(companyId, HttpMethod.Get, "/progress" + RunQuery(runId), null, ct);

    public Task<DocumentationRefreshState> SaveDocumentationRefreshModeAsync(Guid companyId, string mode, CancellationToken ct = default) =>
        DocumentationRefreshAsync<DocumentationRefreshState>(companyId, HttpMethod.Put, "", new SetDocumentationRefreshMode(mode), ct);

    public Task<DocumentationRefreshState> RefreshDocumentationAsync(Guid companyId, Guid? threadId = null, CancellationToken ct = default) =>
        DocumentationRefreshAsync<DocumentationRefreshState>(companyId, HttpMethod.Post, threadId is Guid id ? $"/{id:D}" : "", null, ct);

    private static string RunQuery(Guid? runId) => runId is Guid id ? $"?runId={id:D}" : "";

    private async Task<TResult> DocumentationRefreshAsync<TResult>(Guid companyId, HttpMethod method,
        string suffix, SetDocumentationRefreshMode? input, CancellationToken ct) where TResult : class
    {
        if (offline) throw new InvalidOperationException("Documentation refresh requires the online API.");
        var path = $"api/companies/{companyId:D}/document-onboarding/refresh{suffix}";
        using var content = input is null ? null : JsonContent.Create(input);
        using var response = await transport.SendAsync(companyId, method, path, content, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<TResult>(cancellationToken: ct)
            ?? throw new InvalidOperationException("Documentation refresh response was empty.");
    }

    public async Task<DocumentOnboardingReport> OnboardingAsync(Guid companyId, bool start, string? section = null, CancellationToken ct = default)
    {
        if (offline) throw new InvalidOperationException("Document onboarding requires the online API.");
        var path = $"api/companies/{companyId:D}/document-onboarding";
        if (section is not null) path += $"?section={Uri.EscapeDataString(section)}";
        using var response = await transport.SendAsync(companyId, start ? HttpMethod.Post : HttpMethod.Get, path, null, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<DocumentOnboardingReport>(cancellationToken: ct)
            ?? throw new InvalidOperationException("Document onboarding response was empty.");
    }

    public async Task<CompanyKnowledgeDocumentDto> GetAsync(Guid companyId, Guid documentId, CancellationToken ct = default)
    {
        if (offline) throw new InvalidOperationException("Company document records require the online API.");
        using var response = await transport.SendAsync(companyId, HttpMethod.Get, $"api/companies/{companyId:D}/documents/{documentId:D}", null, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CompanyKnowledgeDocumentDto>(cancellationToken: ct) ?? throw new InvalidOperationException("Document record is unavailable.");
    }
}
