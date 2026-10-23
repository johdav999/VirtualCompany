using VirtualCompany.Shared.Contracts.Companies;
namespace VirtualCompany.Application.Companies;
public interface ITestCompanyCustomerInvoiceService
{
    Task<TestCompanyCustomerInvoiceSetupDto> SetupAsync(Guid companyId, CancellationToken ct);
    Task<TestCompanyCustomerInvoiceRunDto> GenerateAsync(Guid companyId, GenerateTestCompanyCustomerInvoicesRequest request, CancellationToken ct);
    Task<IReadOnlyList<TestCompanyCustomerInvoiceRunDto>> ListAsync(Guid companyId, CancellationToken ct);
    Task<TestCompanyCustomerInvoiceRunDto> ResumeAsync(Guid companyId, Guid runId, CancellationToken ct);
    Task<(Stream Content, string FileName)> DownloadAsync(Guid companyId, Guid runId, string stepKey, CancellationToken ct);
}
public sealed record TestCompanyCustomerInvoiceRequestedMessage(Guid CompanyId, Guid RunId) { public long ExecutionGeneration { get; init; } }
public interface ITestCompanyCustomerInvoiceDispatcher
{ Task ProcessAsync(TestCompanyCustomerInvoiceRequestedMessage message, CancellationToken ct); }
