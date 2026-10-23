using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("api/test-companies/{companyId:guid}/simulated-bank")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
[RequireCompanyContext]
public sealed class TestCompanyBankController(ITestCompanyBankService service) : ControllerBase
{
    [HttpGet] public Task<ActionResult<SimulatedBankSetupDto>> Get(Guid companyId, CancellationToken ct) => Execute(() => service.GetAsync(companyId, ct));
    [HttpPost("bindings")] public Task<ActionResult<SimulatedBankBindingDto>> Configure(Guid companyId, ConfigureSimulatedBankRequest request, CancellationToken ct) => Execute(() => service.ConfigureAsync(companyId, request, ct));
    [HttpPost("bindings/{bindingId:guid}/revoke")] public Task<ActionResult<bool>> Revoke(Guid companyId, Guid bindingId, CancellationToken ct) => Execute(async () => { await service.RevokeAsync(companyId, bindingId, ct); return true; });
    [HttpPost("transactions")] public Task<ActionResult<IReadOnlyList<SimulatedBankTransactionDto>>> Insert(Guid companyId, InsertSimulatedBankInputsRequest request, CancellationToken ct) => Execute(() => service.InsertAsync(companyId, request, ct));
    [HttpGet("bindings/{bindingId:guid}/transactions")] public Task<ActionResult<IReadOnlyList<SimulatedBankTransactionDto>>> Transactions(Guid companyId, Guid bindingId, CancellationToken ct) => Execute(() => service.TransactionsAsync(companyId, bindingId, ct));
    private async Task<ActionResult<T>> Execute<T>(Func<Task<T>> action)
    {
        try { return Ok(await action()); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return Problem(statusCode: 409, detail: ex.Message, extensions: new Dictionary<string, object?> { ["code"] = ex.Code }); }
    }
}
