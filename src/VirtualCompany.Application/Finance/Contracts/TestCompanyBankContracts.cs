using VirtualCompany.Application.Companies;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Application.Finance;

public interface ITestCompanyBankService
{
    Task<SimulatedBankSetupDto> GetAsync(Guid companyId, CancellationToken ct);
    Task<SimulatedBankBindingDto> ConfigureAsync(Guid companyId, ConfigureSimulatedBankRequest request, CancellationToken ct);
    Task RevokeAsync(Guid companyId, Guid bindingId, CancellationToken ct);
    Task<IReadOnlyList<SimulatedBankTransactionDto>> InsertAsync(Guid companyId, InsertSimulatedBankInputsRequest request, CancellationToken ct);
    Task<IReadOnlyList<SimulatedBankTransactionDto>> TransactionsAsync(Guid companyId, Guid bindingId, CancellationToken ct);
}

// Dispatch admission is followed by exact connection/account checks in Finance and in the adapter.
public interface ITestCompanyFinancialDispatchPolicy
{
    Task<TestCompanyActionDecision> EvaluateAsync(Guid companyId, CancellationToken ct);
}
public interface ITestCompanyPaymentRouteGuard
{
    Task CheckAsync(Guid companyId, Guid connectionId, Guid accountId, CancellationToken ct);
}
