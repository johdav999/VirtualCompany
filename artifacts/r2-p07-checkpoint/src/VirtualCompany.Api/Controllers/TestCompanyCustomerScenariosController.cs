using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("api/test-companies/{companyId:guid}/customer-scenarios")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
[RequireCompanyContext]
public sealed class TestCompanyCustomerScenariosController(ITestCompanyCustomerScenarioService service) : ControllerBase
{
    [HttpGet("setup")] public Task<ActionResult<TestCompanyCustomerScenarioSetupDto>> Setup(Guid companyId, CancellationToken ct) => Execute(() => service.SetupAsync(companyId, ct));
    [HttpGet] public Task<ActionResult<IReadOnlyList<TestCompanyCustomerScenarioRunDto>>> List(Guid companyId, CancellationToken ct) => Execute(() => service.ListAsync(companyId, ct));
    [HttpGet("{runId:guid}")] public Task<ActionResult<TestCompanyCustomerScenarioRunDto>> Get(Guid companyId, Guid runId, CancellationToken ct) => Execute(() => service.GetAsync(companyId, runId, ct));
    [HttpPost] public Task<ActionResult<TestCompanyCustomerScenarioRunDto>> Start(Guid companyId, RunTestCompanyCustomerScenarioRequest request, CancellationToken ct) => Execute(() => service.StartAsync(companyId, request, ct), true);
    [HttpPost("{runId:guid}/resume")] public Task<ActionResult<TestCompanyCustomerScenarioRunDto>> Resume(Guid companyId, Guid runId, CancellationToken ct) => Execute(() => service.ResumeAsync(companyId, runId, ct), true);
    private async Task<ActionResult<T>> Execute<T>(Func<Task<T>> action, bool accepted = false)
    {
        try { var value = await action(); return accepted ? Accepted(value) : Ok(value); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return Problem(statusCode: 409, detail: ex.Message, extensions: new Dictionary<string, object?> { ["code"] = ex.Code }); }
    }
}
