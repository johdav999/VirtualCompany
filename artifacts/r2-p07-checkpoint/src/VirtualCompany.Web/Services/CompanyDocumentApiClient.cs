using System.Net.Http.Json;
using VirtualCompany.Application.Documents;

namespace VirtualCompany.Web.Services;
public sealed class CompanyDocumentApiClient(ICompanyApiTransport transport, bool offline)
{
    public async Task<CompanyKnowledgeDocumentDto> GetAsync(Guid companyId, Guid documentId, CancellationToken ct = default)
    {
        if (offline) throw new InvalidOperationException("Company document records require the online API.");
        using var response = await transport.SendAsync(companyId, HttpMethod.Get, $"api/companies/{companyId:D}/documents/{documentId:D}", null, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CompanyKnowledgeDocumentDto>(cancellationToken: ct) ?? throw new InvalidOperationException("Document record is unavailable.");
    }
}
