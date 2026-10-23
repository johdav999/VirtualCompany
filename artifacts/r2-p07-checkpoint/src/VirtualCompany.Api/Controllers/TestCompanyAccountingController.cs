using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Finance;
namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("api/test-companies/{companyId:guid}/accounting")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
[RequireCompanyContext]
public sealed class TestCompanyAccountingController(ITestCompanyAccountingService service) : ControllerBase
{
    [HttpGet] public Task<IActionResult> Get(Guid companyId, CancellationToken ct) => Run(async () => Ok(await service.GetAsync(companyId, ct)));
    [HttpPut("binding")] public Task<IActionResult> Bind(Guid companyId, BindTestCompanyAccountingRequest request, CancellationToken ct) =>
        Run(async () => Ok(await service.BindAsync(companyId, request, ct)));
    [HttpPost("binding/revoke")] public Task<IActionResult> Revoke(Guid companyId, RevokeTestCompanyAccountingRequest request, CancellationToken ct) =>
        Run(async () => { await service.RevokeAsync(companyId, request, ct); return NoContent(); });
    [HttpGet("operations")] public Task<IActionResult> Operations(Guid companyId, CancellationToken ct) => Run(async () => Ok(await service.OperationsAsync(companyId, ct)));
    [HttpPost("exports")] public Task<IActionResult> Queue(Guid companyId, QueueTestCompanyAccountingExportRequest request, CancellationToken ct) =>
        Run(async () => Ok(await service.QueueAsync(companyId, request, ct)));
    [HttpPost("exports/{exportId:guid}/execute")] public Task<IActionResult> Execute(Guid companyId, Guid exportId, CancellationToken ct) =>
        Run(async () => { await service.RequestExecutionAsync(companyId, exportId, ct); return Accepted(); });
    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return Problem(statusCode: ex.Code.EndsWith("revision_conflict") ? 409 : 400,
            title: "Accounting test operation unavailable", detail: ex.Message, extensions: new Dictionary<string, object?> { ["code"] = ex.Code }); }
        catch (AccountingAuthorityException ex) { return Problem(statusCode: 409, title: "Accounting authority prevents export", detail: ex.Message); }
    }
}
