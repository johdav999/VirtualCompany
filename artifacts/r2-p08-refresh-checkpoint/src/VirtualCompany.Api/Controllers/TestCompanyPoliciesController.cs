using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Companies;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("api/test-companies/{companyId:guid}/policy")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
[RequireCompanyContext]
public sealed class TestCompanyPoliciesController(ITestCompanyPolicyService policies) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<TestCompanyPolicyDto>> GetAsync(Guid companyId, CancellationToken ct)
    {
        try { return Ok(await policies.GetAsync(companyId, ct)); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return Failure(ex); }
    }

    [HttpPut]
    public async Task<ActionResult<TestCompanyPolicyDto>> UpdateAsync(Guid companyId, UpdateTestCompanyPolicyRequest request, CancellationToken ct)
    {
        try { return Ok(await policies.UpdateAsync(companyId, request, ct)); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return Failure(ex); }
    }

    private ObjectResult Failure(TestCompanyException ex) => Problem(
        statusCode: ex.Code == TestCompanyPolicyReasonCodes.Conflict ? 409 : 400,
        title: "Test company policy could not be updated", detail: ex.Message,
        extensions: new Dictionary<string, object?> { ["code"] = ex.Code });
}
