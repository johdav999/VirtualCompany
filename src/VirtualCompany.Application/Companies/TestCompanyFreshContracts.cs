using VirtualCompany.Shared.Contracts.Companies;
namespace VirtualCompany.Application.Companies;
public interface ITestCompanyFreshService
{
    Task<FreshTestCompanyOperationDto> CreateAsync(Guid sourceCompanyId, CreateFreshTestCompanyRequest request, CancellationToken ct);
    Task<FreshTestCompanyOperationDto> ResumeAsync(Guid sourceCompanyId, Guid operationId, CancellationToken ct);
    Task<IReadOnlyList<FreshTestCompanyOperationDto>> ListAsync(Guid sourceCompanyId, CancellationToken ct);
    Task<FreshTestCompanyOperationDto> GetAsync(Guid sourceCompanyId, Guid operationId, CancellationToken ct);
}
