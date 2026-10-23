using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Web.Services;

public sealed partial class TestCompanyApiClient
{
    public Task<IReadOnlyList<TestCompanyTemplateDto>> TemplatesAsync(Guid companyId, CancellationToken ct = default) =>
        SendAsync<IReadOnlyList<TestCompanyTemplateDto>>(companyId, HttpMethod.Get, "templates", null, ct);

    public Task<TestCompanyExecutionDiagnosticsDto> ExecutionAsync(Guid companyId, CancellationToken ct = default) =>
        SendAsync<TestCompanyExecutionDiagnosticsDto>(companyId, HttpMethod.Get, "execution", null, ct);
}
