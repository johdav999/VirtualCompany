using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Support;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Support;

namespace VirtualCompany.Api.Controllers;

[ApiController, Route("api/support/settings/signature"), Authorize(Policy = CompanyPolicies.CompanyOwnerOrAdmin), RequireCompanyContext]
public sealed class SupportSignatureController(ISupportSignatureSettings settings, ICompanyContextAccessor context) : ControllerBase
{
    private Guid Company => context.CompanyId ?? throw new UnauthorizedAccessException();

    [HttpGet]
    public Task<SupportSignatureSettings> Read(CancellationToken ct) => settings.ReadAsync(Company, ct);

    [HttpPut]
    public async Task<ActionResult<SupportSignatureSettings>> Save(UpdateSupportSignature update, CancellationToken ct)
    {
        try { return Ok(await settings.SaveAsync(Company, context.UserId ?? throw new UnauthorizedAccessException(), update, ct)); }
        catch (ArgumentException e) when (e.Message == "support.signature.invalid") { return BadRequest(); }
        catch (InvalidOperationException e) when (e.Message == "support.signature.changed") { return Conflict(); }
    }
}
