using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Products;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("api/companies/{companyId:guid}/products")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
[RequireCompanyContext]
public sealed class ProductsController(ICompanyContextAccessor context, IProductCatalogQuery query,
    IProductCatalogCommands commands, ICatalogFileImportService fileImports) : ControllerBase
{
    private static readonly JsonSerializerOptions ImportJsonOptions = new(JsonSerializerDefaults.Web);

    [HttpGet]
    public Task<IActionResult> Workspace(Guid companyId, CancellationToken ct) =>
        Execute(companyId, async () => Ok(await query.WorkspaceAsync(companyId, ct)));

    [HttpGet("offerings")]
    public Task<IActionResult> Offerings(Guid companyId, string? market, string? channel, CancellationToken ct) =>
        Execute(companyId, async () => Ok(await query.ListAsync(companyId, ct, market, channel)));

    [HttpGet("offerings/{revisionId:guid}")]
    public Task<IActionResult> Revision(Guid companyId, Guid revisionId, string? market, string? channel, CancellationToken ct) =>
        Execute(companyId, async () => await query.GetAsync(companyId, revisionId, ct, market, channel) is { } row ? Ok(row) : NotFound());

    [HttpGet("imports")]
    [Authorize(Policy = CompanyPolicies.CompanyOwnerOrAdmin)]
    public Task<IActionResult> Imports(Guid companyId, CancellationToken ct) =>
        Execute(companyId, async () => Ok(await query.ImportsAsync(companyId, ct)));

    [HttpPost("file-imports/preview")]
    [Authorize(Policy = CompanyPolicies.CompanyOwnerOrAdmin)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(CatalogFileImportLimits.RequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = CatalogFileImportLimits.RequestBytes, ValueLengthLimit = 32 * 1024)]
    public Task<IActionResult> PreviewFileImport(Guid companyId, IFormFile? file, [FromForm] string? options, CancellationToken ct) =>
        Execute(companyId, async () =>
        {
            ArgumentNullException.ThrowIfNull(file);
            await using var stream = file.OpenReadStream();
            return Ok(await fileImports.PreviewAsync(companyId, file.FileName, stream, ReadImportOptions(options), ct));
        });

    [HttpPost("file-imports/commit")]
    [Authorize(Policy = CompanyPolicies.CompanyOwnerOrAdmin)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(CatalogFileImportLimits.RequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = CatalogFileImportLimits.RequestBytes, ValueLengthLimit = 32 * 1024)]
    public Task<IActionResult> CommitFileImport(Guid companyId, IFormFile? file, [FromForm] string? options,
        [FromForm] string? previewToken, CancellationToken ct) =>
        Execute(companyId, async () =>
        {
            ArgumentNullException.ThrowIfNull(file);
            ArgumentException.ThrowIfNullOrWhiteSpace(previewToken);
            await using var stream = file.OpenReadStream();
            return Ok(await fileImports.CommitAsync(companyId, file.FileName, stream, ReadImportOptions(options), previewToken, ct));
        });

    [HttpPost("drafts")]
    [Authorize(Policy = CompanyPolicies.CompanyOwnerOrAdmin)]
    public Task<IActionResult> Draft(Guid companyId, SaveCatalogDraftRequest request, CancellationToken ct) =>
        Execute(companyId, async () => Ok(await commands.DraftAsync(companyId, request, ct)));

    [HttpPost("{revisionId:guid}/submit")]
    [Authorize(Policy = CompanyPolicies.CompanyOwnerOrAdmin)]
    public Task<IActionResult> Submit(Guid companyId, Guid revisionId, CancellationToken ct) =>
        Execute(companyId, async () => Ok(await commands.SubmitAsync(companyId, revisionId, ct)));

    [HttpPost("{revisionId:guid}/retire")]
    [Authorize(Policy = CompanyPolicies.CompanyOwnerOrAdmin)]
    public Task<IActionResult> Retire(Guid companyId, Guid revisionId, CancellationToken ct) =>
        Execute(companyId, async () =>
        {
            await commands.RetireAsync(companyId, revisionId, ct);
            return NoContent();
        });

    private static CatalogFileImportOptions ReadImportOptions(string? options)
    {
        if (string.IsNullOrWhiteSpace(options)) return new();
        try
        {
            return JsonSerializer.Deserialize<CatalogFileImportOptions>(options, ImportJsonOptions)
                ?? throw new ArgumentException("catalog_import_options");
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("catalog_import_options", ex);
        }
    }

    private async Task<IActionResult> Execute(Guid companyId, Func<Task<IActionResult>> action)
    {
        if (context.CompanyId != companyId) return Forbid();
        var sv = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv";
        try { return await action(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (ArgumentException)
        {
            return Problem(statusCode: 400, title: sv
                ? "Kontrollera produktuppgifter, pris, giltighet och källa."
                : "Check the product details, pricing, validity and source.");
        }
        catch (InvalidOperationException ex) when (ex.Message == "catalog_import_preview_stale")
        {
            return Problem(statusCode: 409, title: sv
                ? "Förhandsgranska filen igen. Katalogen eller importen har ändrats, eller så har förhandsgranskningen gått ut."
                : "Preview the file again. The catalog or import changed, or the preview expired.");
        }
        catch (Exception ex) when (ex is DbUpdateException || ex is InvalidOperationException && ex.Message.StartsWith("catalog_", StringComparison.Ordinal))
        {
            return Problem(statusCode: 409, title: sv
                ? "Katalogen har ändrats. Läs in den igen och kontrollera koder och version."
                : "The catalog changed. Reload and verify codes and revision.");
        }
    }
}
