using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Companies;
using VirtualCompany.Infrastructure.Observability;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("api/test-companies")]
[Authorize(Policy = CompanyPolicies.AuthenticatedUser)]
public sealed class TestCompaniesController(ITestCompanyService testCompanies) : ControllerBase
{
    [HttpPost]
    [EnableRateLimiting(PlatformRateLimitPolicyNames.Tasks)]
    public async Task<ActionResult<CreateTestCompanyResult>> CreateAsync(
        CreateTestCompanyRequest request, CancellationToken ct)
    {
        try { return Ok(await testCompanies.CreateAsync(request, ct)); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return TestProblem(ex); }
        catch (CompanyOnboardingValidationException ex)
        {
            var problem = new ValidationProblemDetails(ex.Errors.ToDictionary(x => x.Key, x => x.Value))
            {
                Status = StatusCodes.Status400BadRequest, Title = "Check company setup", Detail = ex.Message
            };
            problem.Extensions["code"] = ex.Code;
            return BadRequest(problem);
        }
    }

    [HttpGet("{companyId:guid}/profile")]
    [Authorize(Policy = CompanyPolicies.CompanyMember)]
    [RequireCompanyContext]
    public async Task<ActionResult<TestCompanyProfileDto>> GetProfileAsync(Guid companyId, CancellationToken ct)
    {
        try
        {
            var profile = await testCompanies.GetProfileAsync(companyId, ct);
            return profile is null ? NotFound() : Ok(profile);
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
    }

    private ObjectResult TestProblem(TestCompanyException ex)
    {
        var status = ex.Code switch
        {
            TestCompanyReasonCodes.Disabled => StatusCodes.Status503ServiceUnavailable,
            TestCompanyReasonCodes.IdempotencyConflict or TestCompanyReasonCodes.NameConflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest
        };
        return Problem(statusCode: status, title: "Test company request could not be completed", detail: ex.Message,
            extensions: new Dictionary<string, object?> { ["code"] = ex.Code });
    }
}
