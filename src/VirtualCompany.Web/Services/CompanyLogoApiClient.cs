using System.Net.Http.Json;
using VirtualCompany.Shared.Contracts.Companies;
namespace VirtualCompany.Web.Services;
public sealed class CompanyLogoApiClient(ICompanyApiTransport transport)
{
    public async Task<CompanyLogoDto> GetAsync(Guid company,CancellationToken ct=default)
    { using var response=await transport.SendAsync(company,HttpMethod.Get,$"api/companies/{company:D}/logo",null,ct);return await Read(response,ct); }
    public async Task<CompanyLogoDto> SaveAsync(Guid company,SaveCompanyLogoRequest request,CancellationToken ct=default)
    { using var body=JsonContent.Create(request);using var response=await transport.SendAsync(company,HttpMethod.Put,$"api/companies/{company:D}/logo",body,ct);return await Read(response,ct); }
    private static async Task<CompanyLogoDto> Read(HttpResponseMessage response,CancellationToken ct)
    {
        if(!response.IsSuccessStatusCode)
        {
            var message=response.StatusCode==System.Net.HttpStatusCode.Forbidden ? "Company owner or admin access is required to change the logo." : "Company logo could not be saved. Reload and try again.";
            try { using var json=System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));if(json.RootElement.TryGetProperty("detail",out var detail)&&detail.ValueKind==System.Text.Json.JsonValueKind.String) message=detail.GetString()??message; }catch(System.Text.Json.JsonException){}
            throw new InvalidOperationException(message);
        }
        return await response.Content.ReadFromJsonAsync<CompanyLogoDto>(ct)??throw new InvalidOperationException("Company logo response is unavailable.");
    }
}
