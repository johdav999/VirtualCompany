using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Companies;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("api/test-companies/{companyId:guid}/execution")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
[RequireCompanyContext]
public sealed class TestCompanyExecutionController(ITestCompanyExecutionBoundary execution) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<TestCompanyExecutionDiagnosticsDto>> Get(Guid companyId, CancellationToken ct)
    {
        try { return Ok(await execution.GetAsync(companyId, ct)); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return Problem(statusCode: 409, detail: ex.Message, extensions: new Dictionary<string, object?> { ["code"] = ex.Code }); }
    }
}
