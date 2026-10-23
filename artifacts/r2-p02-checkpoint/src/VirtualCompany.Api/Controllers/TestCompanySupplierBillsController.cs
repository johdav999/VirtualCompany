using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Controllers;

[ApiController, Route("api/test-companies/{companyId:guid}/supplier-bills")]
[Authorize(Policy = CompanyPolicies.CompanyMember), RequireCompanyContext]
public sealed class TestCompanySupplierBillsController(ITestCompanySupplierBillService service) : ControllerBase
{
    [HttpGet("setup")]
    public Task<ActionResult<TestCompanySupplierBillSetupDto>> Setup(Guid companyId, CancellationToken ct) => Call(() => service.SetupAsync(companyId, ct));
    [HttpPost]
    public Task<ActionResult<TestCompanySupplierBillRunDto>> Send(Guid companyId, SendTestCompanySupplierBillsRequest request, CancellationToken ct) => Call(() => service.SendAsync(companyId, request, ct), true);
    [HttpGet]
    public Task<ActionResult<IReadOnlyList<TestCompanySupplierBillRunDto>>> List(Guid companyId, CancellationToken ct) => Call(() => service.ListAsync(companyId, ct));
    [HttpGet("{runId:guid}")]
    public Task<ActionResult<TestCompanySupplierBillRunDto>> Get(Guid companyId, Guid runId, CancellationToken ct) =>
        Call(async () => await service.GetAsync(companyId, runId, ct) ?? throw new TestCompanyException("test_company_supplier_invalid", "Supplier run was not found in this company."));
    [HttpGet("{runId:guid}/pdf/{stepKey}")]
    public async Task<IActionResult> Pdf(Guid companyId, Guid runId, string stepKey, CancellationToken ct)
    {
        try { var file = await service.DownloadAsync(companyId, runId, stepKey, ct); return File(file.Content, "application/pdf", file.FileName); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException) { return NotFound(); }
    }
    [HttpPost("{runId:guid}/observe")]
    public Task<ActionResult<TestCompanySupplierBillRunDto>> Observe(Guid companyId, Guid runId, CancellationToken ct) => Call(() => service.ObserveAsync(companyId, runId, ct), true);
    private async Task<ActionResult<T>> Call<T>(Func<Task<T>> action, bool accepted = false)
    {
        try { var value = await action(); return accepted ? Accepted(value) : value; }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return Problem(statusCode: ex.Code == "test_company_supplier_conflict" ? 409 : 400, title: "Supplier scenario could not proceed", detail: ex.Message, extensions: new Dictionary<string, object?> { ["code"] = ex.Code }); }
        catch (MailboxProviderExecutionException) { return Problem(statusCode: 400, title: "Supplier email is blocked", detail: "Approve the current supplier connection and receiving address in test email permissions before requesting this scenario."); }
        catch (InvalidOperationException) { return Problem(statusCode: 400, title: "Mailbox setup is incomplete", detail: "Reconnect the controlled sender and Finance receiving mailbox, then retry the original request."); }
    }
}
