using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Web.Services;

public sealed partial class TestCompanyApiClient(HttpClient http, ICompanyApiTransport transport, bool offline,
    IApiProblemMessageResolver? problems = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public async Task<CreateTestCompanyResult> CreateAsync(CreateTestCompanyRequest request, CancellationToken ct = default)
    {
        EnsureOnline();
        try { using var response = await http.PostAsJsonAsync("api/test-companies", request, Json, ct); return await ReadAsync<CreateTestCompanyResult>(response, ct); }
        catch (HttpRequestException) { throw Network(); }
    }
    public Task<TestCompanyProfileDto> ProfileAsync(Guid id, CancellationToken ct = default) => SendAsync<TestCompanyProfileDto>(id, HttpMethod.Get, "profile", null, ct);
    public Task<FreshTestCompanyOperationDto> CreateFreshAsync(Guid source, CreateFreshTestCompanyRequest request, CancellationToken ct = default) => SendAsync<FreshTestCompanyOperationDto>(source,HttpMethod.Post,"fresh-companies",request,ct);
    public Task<IReadOnlyList<FreshTestCompanyOperationDto>> FreshOperationsAsync(Guid source,CancellationToken ct=default)=>SendAsync<IReadOnlyList<FreshTestCompanyOperationDto>>(source,HttpMethod.Get,"fresh-companies",null,ct);
    public Task<FreshTestCompanyOperationDto> ResumeFreshAsync(Guid source,Guid operation,CancellationToken ct=default)=>SendAsync<FreshTestCompanyOperationDto>(source,HttpMethod.Post,$"fresh-companies/{operation:D}/resume",new{},ct);
    public Task<TestCompanyPolicyDto> PolicyAsync(Guid id, CancellationToken ct = default) => SendAsync<TestCompanyPolicyDto>(id, HttpMethod.Get, "policy", null, ct);
    public Task<TestCompanyPolicyDto> SavePolicyAsync(Guid id, UpdateTestCompanyPolicyRequest request, CancellationToken ct = default) => SendAsync<TestCompanyPolicyDto>(id, HttpMethod.Put, "policy", request, ct);
    public Task<TestCompanyRunDto> PopulateAsync(Guid id, PopulateTestCompanyRequest request, CancellationToken ct = default) => SendAsync<TestCompanyRunDto>(id, HttpMethod.Post, "populate", request, ct);
    public Task<IReadOnlyList<TestCompanyRunDto>> RunsAsync(Guid id, CancellationToken ct = default) => SendAsync<IReadOnlyList<TestCompanyRunDto>>(id, HttpMethod.Get, "runs", null, ct);
    public Task<TestCompanyRunDto> RunAsync(Guid id, Guid runId, CancellationToken ct = default) => SendAsync<TestCompanyRunDto>(id, HttpMethod.Get, $"runs/{runId:D}", null, ct);
    public Task<TestCompanySupplierBillSetupDto> SupplierSetupAsync(Guid id, CancellationToken ct = default) => SendAsync<TestCompanySupplierBillSetupDto>(id, HttpMethod.Get, "supplier-bills/setup", null, ct);
    public Task<TestCompanySupplierBillRunDto> SendSupplierBillsAsync(Guid id, SendTestCompanySupplierBillsRequest request, CancellationToken ct = default) => SendAsync<TestCompanySupplierBillRunDto>(id, HttpMethod.Post, "supplier-bills", request, ct);
    public Task<IReadOnlyList<TestCompanySupplierBillRunDto>> SupplierRunsAsync(Guid id, CancellationToken ct = default) => SendAsync<IReadOnlyList<TestCompanySupplierBillRunDto>>(id, HttpMethod.Get, "supplier-bills", null, ct);
    public Task<TestCompanySupplierBillRunDto> ObserveSupplierRunAsync(Guid id, Guid runId, CancellationToken ct = default) => SendAsync<TestCompanySupplierBillRunDto>(id, HttpMethod.Post, $"supplier-bills/{runId:D}/observe", new { }, ct);
    public async Task<byte[]> SupplierPdfAsync(Guid id, Guid runId, string stepKey, CancellationToken ct = default)
    {
        EnsureOnline();
        using var response = await transport.SendAsync(id, HttpMethod.Get, $"api/test-companies/{id:D}/supplier-bills/{runId:D}/pdf/{Uri.EscapeDataString(stepKey)}", null, ct);
        if (!response.IsSuccessStatusCode) throw new TestCompanyApiException("The retained supplier PDF could not be loaded.", response.StatusCode);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }
    private async Task<T> SendAsync<T>(Guid id, HttpMethod method, string path, object? payload, CancellationToken ct)
    {
        EnsureOnline();
        try { using var response = await transport.SendAsync(id, method, $"api/test-companies/{id:D}/{path}", payload is null ? null : JsonContent.Create(payload), ct); return await ReadAsync<T>(response, ct); }
        catch (HttpRequestException) { throw Network(); }
    }
    public Task<TestCompanyCustomerInvoiceSetupDto> InvoiceSetupAsync(Guid id, CancellationToken ct = default) => SendAsync<TestCompanyCustomerInvoiceSetupDto>(id, HttpMethod.Get, "customer-invoices/setup", null, ct);
    public Task<TestCompanyCustomerInvoiceRunDto> GenerateInvoicesAsync(Guid id, GenerateTestCompanyCustomerInvoicesRequest request, CancellationToken ct = default) => SendAsync<TestCompanyCustomerInvoiceRunDto>(id, HttpMethod.Post, "customer-invoices", request, ct);
    public Task<IReadOnlyList<TestCompanyCustomerInvoiceRunDto>> InvoiceRunsAsync(Guid id, CancellationToken ct = default) => SendAsync<IReadOnlyList<TestCompanyCustomerInvoiceRunDto>>(id, HttpMethod.Get, "customer-invoices", null, ct);
    public Task<TestCompanyCustomerInvoiceRunDto> ResumeInvoiceRunAsync(Guid id, Guid runId, CancellationToken ct = default) => SendAsync<TestCompanyCustomerInvoiceRunDto>(id, HttpMethod.Post, $"customer-invoices/{runId:D}/resume", new { }, ct);
    public async Task<byte[]> InvoicePdfAsync(Guid id, Guid runId, string stepKey, CancellationToken ct = default) {
        EnsureOnline(); using var response = await transport.SendAsync(id, HttpMethod.Get, $"api/test-companies/{id:D}/customer-invoices/{runId:D}/pdf/{Uri.EscapeDataString(stepKey)}", null, ct);
        if (!response.IsSuccessStatusCode) throw new TestCompanyApiException("The issued invoice PDF could not be loaded.", response.StatusCode);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }
    private async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
        {
            ApiProblemResponse? problem = null;
            if (response.Content.Headers.ContentType?.MediaType is "application/json" or "application/problem+json")
                try { problem = await response.Content.ReadFromJsonAsync<ApiProblemResponse>(Json, ct); } catch (JsonException) { }
            var fallback = problem?.Errors?.SelectMany(x => x.Value).FirstOrDefault() ?? problem?.Detail ?? problem?.Title ?? "The test company request was rejected. Refresh your access and try again.";
            throw new TestCompanyApiException(problems?.Resolve(problem, fallback) ?? fallback, response.StatusCode);
        }
        return await response.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw new TestCompanyApiException("The test company service returned no result. Retry the same request reference.");
    }
    private void EnsureOnline() { if (offline) throw new TestCompanyApiException("Test company controls require the online API. No data is created in offline mode."); }
    private static TestCompanyApiException Network() => new("The service could not be reached. Refresh or retry the same request; its outcome may already be recorded.");
}
public sealed class TestCompanyApiException(string message, HttpStatusCode? status = null) : Exception(message)
{ public HttpStatusCode? Status { get; } = status; }
