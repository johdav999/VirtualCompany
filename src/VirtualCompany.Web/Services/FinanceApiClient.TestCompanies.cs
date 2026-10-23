using System.Net.Http.Json;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Web.Services;

public sealed partial class FinanceApiClient
{
    private static string TestFinanceRoute(Guid company, string path) => $"api/test-companies/{company:D}/{path}";
    private async Task<T> TestFinanceReadAsync<T>(Guid company, string path, CancellationToken ct)
    {
        EnsureOnlineMutation();
        try { return await SendCompanyScopedGetAsync<T>(company, TestFinanceRoute(company, path), false, ct)
            ?? throw new FinanceApiException("The test Finance service returned no result. Refresh or retry the original request."); }
        catch (HttpRequestException ex) { throw CreateNetworkException(ex); }
    }
    private Task<T> TestFinanceWriteAsync<T>(Guid company, HttpMethod method, string path, object request, CancellationToken ct)
    {
        EnsureOnlineMutation();
        return SendCompanyScopedAsync<object, T>(company, method, TestFinanceRoute(company, path), request, ct);
    }
    private async Task TestFinanceCommandAsync(Guid company, string path, object request, CancellationToken ct)
    {
        EnsureOnlineMutation();
        try {
            using var response = await _transport.SendAsync(company, HttpMethod.Post, TestFinanceRoute(company, path), JsonContent.Create(request), ct);
            if (!response.IsSuccessStatusCode) throw await CreateExceptionAsync(response, ct);
        } catch (HttpRequestException ex) { throw CreateNetworkException(ex); }
    }
    public Task<SimulatedBankSetupDto> TestBankAsync(Guid c, CancellationToken ct = default) => TestFinanceReadAsync<SimulatedBankSetupDto>(c, "simulated-bank", ct);
    public Task<SimulatedBankBindingDto> ConfigureTestBankAsync(Guid c, ConfigureSimulatedBankRequest r, CancellationToken ct = default) => TestFinanceWriteAsync<SimulatedBankBindingDto>(c, HttpMethod.Post, "simulated-bank/bindings", r, ct);
    public Task RevokeTestBankAsync(Guid c, Guid binding, CancellationToken ct = default) => TestFinanceCommandAsync(c, $"simulated-bank/bindings/{binding:D}/revoke", new { }, ct);
    public Task<IReadOnlyList<SimulatedBankTransactionDto>> TestBankTransactionsAsync(Guid c, Guid binding, CancellationToken ct = default) => TestFinanceReadAsync<IReadOnlyList<SimulatedBankTransactionDto>>(c, $"simulated-bank/bindings/{binding:D}/transactions", ct);
    public Task<IReadOnlyList<SimulatedBankTransactionDto>> InsertTestBankInputsAsync(Guid c, InsertSimulatedBankInputsRequest r, CancellationToken ct = default) => TestFinanceWriteAsync<IReadOnlyList<SimulatedBankTransactionDto>>(c, HttpMethod.Post, "simulated-bank/transactions", r, ct);
    public Task<TestCompanyAccountingSetupDto> TestAccountingAsync(Guid c, CancellationToken ct = default) => TestFinanceReadAsync<TestCompanyAccountingSetupDto>(c, "accounting", ct);
    public Task<TestCompanyAccountingBindingDto> BindTestAccountingAsync(Guid c, BindTestCompanyAccountingRequest r, CancellationToken ct = default) => TestFinanceWriteAsync<TestCompanyAccountingBindingDto>(c, HttpMethod.Put, "accounting/binding", r, ct);
    public Task RevokeTestAccountingAsync(Guid c, RevokeTestCompanyAccountingRequest r, CancellationToken ct = default) => TestFinanceCommandAsync(c, "accounting/binding/revoke", r, ct);
    public Task<IReadOnlyList<TestCompanyAccountingOperationDto>> TestAccountingOperationsAsync(Guid c, CancellationToken ct = default) => TestFinanceReadAsync<IReadOnlyList<TestCompanyAccountingOperationDto>>(c, "accounting/operations", ct);
    public Task<TestCompanyAccountingOperationDto> QueueTestAccountingExportAsync(Guid c, QueueTestCompanyAccountingExportRequest r, CancellationToken ct = default) => TestFinanceWriteAsync<TestCompanyAccountingOperationDto>(c, HttpMethod.Post, "accounting/exports", r, ct);
    public Task ExecuteTestAccountingExportAsync(Guid c, Guid export, CancellationToken ct = default) => TestFinanceCommandAsync(c, $"accounting/exports/{export:D}/execute", new { }, ct);
    public Task<TestCompanyCustomerScenarioSetupDto> CustomerScenarioSetupAsync(Guid c, CancellationToken ct = default) => TestFinanceReadAsync<TestCompanyCustomerScenarioSetupDto>(c, "customer-scenarios/setup", ct);
    public Task<IReadOnlyList<TestCompanyCustomerScenarioRunDto>> CustomerScenariosAsync(Guid c, CancellationToken ct = default) => TestFinanceReadAsync<IReadOnlyList<TestCompanyCustomerScenarioRunDto>>(c, "customer-scenarios", ct);
    public Task<TestCompanyCustomerScenarioRunDto> RunCustomerScenarioAsync(Guid c, RunTestCompanyCustomerScenarioRequest r, CancellationToken ct = default) => TestFinanceWriteAsync<TestCompanyCustomerScenarioRunDto>(c, HttpMethod.Post, "customer-scenarios", r, ct);
    public Task<TestCompanyCustomerScenarioRunDto> ResumeCustomerScenarioAsync(Guid c, Guid run, CancellationToken ct = default) => TestFinanceWriteAsync<TestCompanyCustomerScenarioRunDto>(c, HttpMethod.Post, $"customer-scenarios/{run:D}/resume", new { }, ct);
}
