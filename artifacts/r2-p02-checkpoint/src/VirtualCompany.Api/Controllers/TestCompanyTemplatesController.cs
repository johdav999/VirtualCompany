using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Companies;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("api/test-companies/{companyId:guid}/templates")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
[RequireCompanyContext]
public sealed class TestCompanyTemplatesController(ITestCompanyTemplateCatalogue catalogue) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<TestCompanyTemplateDto>>> List(Guid companyId, CancellationToken ct)
    {
        try { return Ok(await catalogue.ListAsync(companyId, ct)); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return Problem(statusCode: 400, title: "Test company templates unavailable", detail: ex.Message,
            extensions: new Dictionary<string, object?> { ["code"] = ex.Code }); }
    }
}
