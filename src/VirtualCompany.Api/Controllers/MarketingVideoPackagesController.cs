using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Marketing;
namespace VirtualCompany.Api.Controllers;

[ApiController, Route("api/marketing"), Authorize(Policy = CompanyPolicies.CompanyMember), RequireCompanyContext]
[TypeFilter(typeof(MarketingResponsibilityFilter))]
public sealed class MarketingVideoPackagesController(ICompanyContextAccessor context, IMarketingVideoPackageService packages) : ControllerBase
{
    private Guid Company => context.CompanyId ?? throw new UnauthorizedAccessException();
    private Guid UserId => context.UserId ?? throw new UnauthorizedAccessException();
    [HttpPost("video-packages/{id:guid}/archive"), Authorize(Policy = CompanyPolicies.CompanyManager)]
    public Task<ActionResult<bool>> Archive(Guid id, CancellationToken ct) =>
        Command(async () => { await packages.ArchiveAsync(Company, UserId, id, ct); return true; });
    [HttpGet("content/{briefId:guid}/video-packages")]
    public Task<IReadOnlyList<MarketingVideoPackageDto>> List(Guid briefId, CancellationToken ct) => packages.ListAsync(Company, briefId, ct);
    [HttpPost("content/{briefId:guid}/video-packages"), Authorize(Policy = CompanyPolicies.CompanyManager)]
    public Task<ActionResult<MarketingVideoPackageDto>> Create(Guid briefId, CreateMarketingVideoPackageRequest request, CancellationToken ct) =>
        Command(() => packages.CreateAsync(Company, UserId, briefId, request, ct));
    [HttpPost("video-packages/{id:guid}/exports"), Authorize(Policy = CompanyPolicies.CompanyManager)]
    public Task<ActionResult<MarketingVideoPackageExportDto>> Export(Guid id, ExportMarketingVideoPackageRequest request, CancellationToken ct) =>
        Command(() => packages.ExportAsync(Company, UserId, id, request, ct));
    [HttpGet("video-package-exports/{id:guid}/content")]
    public async Task<IActionResult> Content(Guid id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try { return File(await packages.OpenExportAsync(Company, id, ct), "application/zip", "campaign-package.zip"); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (IOException) { return StatusCode(410); }
        catch (InvalidOperationException e) { return Problem(detail: e.Message, statusCode: 409); }
    }
    private async Task<ActionResult<T>> Command<T>(Func<Task<T>> action)
    {
        try { return Ok(await action()); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (ArgumentException e) { return Problem(detail: e.Message, statusCode: 400); }
        catch (InvalidOperationException e) { return Problem(detail: e.Message, statusCode: 409); }
        catch (IOException) { return Problem(detail: "Local media is unavailable. Check the renderer and retry.", statusCode: 409); }
        catch (Microsoft.EntityFrameworkCore.DbUpdateException) { return Problem(detail: "The package changed. Refresh before continuing.", statusCode: 409); }
    }
}
