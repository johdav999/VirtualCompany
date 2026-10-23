using VirtualCompany.Shared.Contracts.Companies;
namespace VirtualCompany.Application.Companies;
public interface ICompanyLogoService
{
    Task<CompanyLogoDto> GetAsync(Guid companyId, CancellationToken ct);
    Task<CompanyLogoDto> SaveAsync(Guid companyId, Guid userId, SaveCompanyLogoRequest request, CancellationToken ct);
}
