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
public sealed class TestCompanyResetController(ITestCompanyResetService resets) : ControllerBase
{
    [HttpGet("reset-preview")]
    public Task<ActionResult<TestCompanyResetPreviewDto>> Preview(Guid companyId, CancellationToken ct) => Execute(() => resets.PreviewAsync(companyId, ct));
    [HttpPost("reset-previews")]
    public Task<ActionResult<TestCompanyResetPreviewDto>> SavePreview(Guid companyId, CancellationToken ct) => Execute(() => resets.SavePreviewAsync(companyId, ct));
    [HttpPost("resets")]
    public Task<ActionResult<TestCompanyResetProgressDto>> Confirm(Guid companyId, ConfirmTestCompanyResetRequest request, CancellationToken ct) => Execute(() => resets.ConfirmAsync(companyId, request, ct));
    [HttpGet("resets/{resetId:guid}")]
    public Task<ActionResult<TestCompanyResetProgressDto>> Get(Guid companyId, Guid resetId, CancellationToken ct) => Execute(() => resets.GetAsync(companyId, resetId, ct));
    [HttpGet("resets")]
    public Task<ActionResult<IReadOnlyList<TestCompanyResetProgressDto>>> List(Guid companyId, CancellationToken ct) => Execute(() => resets.ListAsync(companyId, ct));
    [HttpPost("resets/{resetId:guid}/recover")]
    public Task<ActionResult<TestCompanyResetProgressDto>> Recover(Guid companyId, Guid resetId, CancellationToken ct) => Execute(() => resets.RecoverAsync(companyId, resetId, ct));
    private async Task<ActionResult<T>> Execute<T>(Func<Task<T>> action)
    {
        try { return Ok(await action()); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return Problem(statusCode: ex.Code == "reset_not_found" ? 404 : 409, detail: ex.Message, extensions: new Dictionary<string, object?> { ["code"] = ex.Code }); }
    }
}
