using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Companies;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("api/test-companies/{companyId:guid}")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
[RequireCompanyContext]
public sealed class TestCompanyPopulationController(ITestCompanyPopulationService population) : ControllerBase
{
    [HttpPost("populate")]
    public async Task<ActionResult<TestCompanyRunDto>> Populate(Guid companyId, PopulateTestCompanyRequest request, CancellationToken ct)
    {
        try { return Accepted(await population.PopulateAsync(companyId, request, ct)); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return Failure(ex); }
    }
    [HttpGet("runs")]
    public async Task<ActionResult<IReadOnlyList<TestCompanyRunDto>>> List(Guid companyId, CancellationToken ct)
    {
        try { return Ok(await population.ListAsync(companyId, ct)); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return Failure(ex); }
    }
    [HttpGet("runs/{runId:guid}")]
    public async Task<ActionResult<TestCompanyRunDto>> Get(Guid companyId, Guid runId, CancellationToken ct)
    {
        try { var run = await population.GetAsync(companyId, runId, ct); return run is null ? NotFound() : Ok(run); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return Failure(ex); }
    }
    [HttpGet("runs/{runId:guid}/steps")]
    public async Task<ActionResult<IReadOnlyList<TestCompanyRunStepDto>>> Steps(Guid companyId, Guid runId, CancellationToken ct)
    {
        try { var run = await population.GetAsync(companyId, runId, ct); return run is null ? NotFound() : Ok(run.Steps); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return Failure(ex); }
    }
    private ObjectResult Failure(TestCompanyException ex) => Problem(statusCode:
        ex.Code is TestCompanyPopulationReasonCodes.Conflict or TestCompanyPopulationReasonCodes.Baseline ? 409 : 400,
        title: "Test company population could not be requested", detail: ex.Message,
        extensions: new Dictionary<string, object?> { ["code"] = ex.Code });
}
