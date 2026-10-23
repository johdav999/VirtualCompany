using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auth;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Companies;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Companies;
namespace VirtualCompany.Api.Controllers;
[ApiController,Route("api/companies/{companyId:guid}/logo"),Authorize(Policy=CompanyPolicies.CompanyMember),RequireCompanyContext]
public sealed class CompanyLogoController(ICompanyLogoService logos,ICompanyContextAccessor context):ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<CompanyLogoDto>> Get(Guid companyId,CancellationToken ct)
    {
        if (context.CompanyId!=companyId) return Forbid();
        Response.Headers.CacheControl="no-store";
        try { return Ok(await logos.GetAsync(companyId,ct)); } catch(KeyNotFoundException) { return NotFound(); }
    }
    [HttpPut,Authorize(Policy=CompanyPolicies.CompanyOwnerOrAdmin),RequestSizeLimit(400000)]
    public async Task<ActionResult<CompanyLogoDto>> Save(Guid companyId,SaveCompanyLogoRequest request,CancellationToken ct)
    {
        if(context.CompanyId!=companyId) return Forbid();
        try { return Ok(await logos.SaveAsync(companyId,context.UserId??throw new UnauthorizedAccessException(),request,ct)); }
        catch(KeyNotFoundException) {return NotFound();}
        catch(ArgumentException e) {return Problem(detail:e.Message,statusCode:400);}
        catch(InvalidOperationException e) {return Problem(detail:e.Message,statusCode:409);}
        catch(DbUpdateException) {return Problem(detail:"Company settings changed. Reload before saving.",statusCode:409);}
    }
}
