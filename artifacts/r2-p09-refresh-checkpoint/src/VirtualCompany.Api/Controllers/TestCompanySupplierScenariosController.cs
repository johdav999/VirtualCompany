using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Controllers;

[ApiController, Route("api/test-companies/{companyId:guid}/supplier-scenarios")]
[Authorize(Policy = CompanyPolicies.CompanyMember), RequireCompanyContext]
public sealed class TestCompanySupplierScenariosController(ITestCompanySupplierScenarioService service) : ControllerBase
{
    [HttpGet("capabilities")]
    public Task<ActionResult<IReadOnlyList<TestCompanySupplierScenarioDefinitionDto>>> Capabilities(Guid companyId, CancellationToken ct) => Call(() => service.CapabilitiesAsync(companyId, ct));
    [HttpPost]
    public Task<ActionResult<TestCompanySupplierScenarioRunDto>> Run(Guid companyId, RunTestCompanySupplierScenarioRequest request, CancellationToken ct) => Call(() => service.RunScenarioAsync(companyId, request, ct), true);
    [HttpGet]
    public Task<ActionResult<IReadOnlyList<TestCompanySupplierScenarioRunDto>>> List(Guid companyId, CancellationToken ct) => Call(() => service.ListScenariosAsync(companyId, ct));
    [HttpGet("{runId:guid}")]
    public Task<ActionResult<TestCompanySupplierScenarioRunDto>> Get(Guid companyId, Guid runId, CancellationToken ct) => Call(() => service.GetScenarioAsync(companyId, runId, ct));
    private async Task<ActionResult<T>> Call<T>(Func<Task<T>> action, bool accepted = false)
    {
        try { var value = await action(); return accepted ? Accepted(value) : value; }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return Problem(statusCode: ex.Code == "test_company_supplier_conflict" ? 409 : 400, title: "Supplier scenario could not proceed", detail: ex.Message, extensions: new Dictionary<string, object?> { ["code"] = ex.Code }); }
        catch (MailboxProviderExecutionException) { return Problem(statusCode: 400, title: "Supplier email is blocked", detail: "Check the controlled sender, receiving mailbox and current test email policy."); }
        catch (InvalidOperationException) { return Problem(statusCode: 400, title: "Supplier setup is incomplete", detail: "Check the scenario prerequisites and mailbox setup, then retry the original request."); }
    }
}
