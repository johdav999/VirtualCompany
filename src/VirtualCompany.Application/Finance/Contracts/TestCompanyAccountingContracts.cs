using VirtualCompany.Shared.Contracts.Finance;
namespace VirtualCompany.Application.Finance;

public interface ITestCompanyAccountingService
{
    Task<TestCompanyAccountingSetupDto> GetAsync(Guid companyId, CancellationToken ct);
    Task<TestCompanyAccountingBindingDto> BindAsync(Guid companyId, BindTestCompanyAccountingRequest request, CancellationToken ct);
    Task RevokeAsync(Guid companyId, RevokeTestCompanyAccountingRequest request, CancellationToken ct);
    Task<TestCompanyAccountingOperationDto> QueueAsync(Guid companyId, QueueTestCompanyAccountingExportRequest request, CancellationToken ct);
    Task<IReadOnlyList<TestCompanyAccountingOperationDto>> OperationsAsync(Guid companyId, CancellationToken ct);
    Task RequestExecutionAsync(Guid companyId, Guid exportId, CancellationToken ct);
}
public sealed record TestCompanyAccountingRequestedMessage(Guid CompanyId, Guid ExportId, long Generation)
{
    public const string Topic = "company.test_accounting.execute_requested";
}
public interface ITestCompanyAccountingDispatcher
{
    Task ProcessAsync(TestCompanyAccountingRequestedMessage message, CancellationToken ct);
}
public interface ITestCompanyAccountingExecutionQueue
{
    Task<bool> TryQueueAsync(Guid companyId, Guid writeRequestId, CancellationToken ct);
}

// Invoked at the actual HTTP boundary, including direct methods and each retry.
public interface ITestCompanyAccountingGate
{
    Task<bool> CheckRouteAsync(FortnoxRequestContext context, string method, string path, string endpoint, CancellationToken ct);
    Task VerifySubmissionAsync(FortnoxRequestContext context, string endpoint, string accessToken, string payloadHash, CancellationToken ct);
}
