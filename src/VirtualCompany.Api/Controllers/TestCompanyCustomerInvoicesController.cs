using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Companies;
namespace VirtualCompany.Api.Controllers;
[ApiController, Route("api/test-companies/{companyId:guid}/customer-invoices")]
[Authorize(Policy = CompanyPolicies.CompanyMember), RequireCompanyContext]
public sealed class TestCompanyCustomerInvoicesController(ITestCompanyCustomerInvoiceService service) : ControllerBase
{
    [HttpGet("setup")] public Task<ActionResult<TestCompanyCustomerInvoiceSetupDto>> Setup(Guid companyId, CancellationToken ct) => Call(() => service.SetupAsync(companyId, ct));
    [HttpGet] public Task<ActionResult<IReadOnlyList<TestCompanyCustomerInvoiceRunDto>>> List(Guid companyId, CancellationToken ct) => Call(() => service.ListAsync(companyId, ct));
    [HttpPost] public Task<ActionResult<TestCompanyCustomerInvoiceRunDto>> Generate(Guid companyId, GenerateTestCompanyCustomerInvoicesRequest request, CancellationToken ct) => Call(() => service.GenerateAsync(companyId, request, ct), true);
    [HttpPost("{runId:guid}/resume")] public Task<ActionResult<TestCompanyCustomerInvoiceRunDto>> Resume(Guid companyId, Guid runId, CancellationToken ct) => Call(() => service.ResumeAsync(companyId, runId, ct), true);
    [HttpGet("{runId:guid}/pdf/{stepKey}")]
    public async Task<IActionResult> Pdf(Guid companyId, Guid runId, string stepKey, CancellationToken ct) {
        try { var file = await service.DownloadAsync(companyId, runId, stepKey, ct); return File(file.Content, "application/pdf", file.FileName); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (Exception ex) when (ex is TestCompanyException or CustomerInvoiceDeliveryException) { return NotFound(); }
    }
    private async Task<ActionResult<T>> Call<T>(Func<Task<T>> action, bool accepted = false) {
        try { var result = await action(); return accepted ? Accepted(result) : result; }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return Problem(statusCode: ex.Code == "test_company_invoice_conflict" ? 409 : 400, title: "Customer invoice run could not proceed", detail: ex.Message, extensions: new Dictionary<string, object?> { ["code"] = ex.Code }); }
    }
}
