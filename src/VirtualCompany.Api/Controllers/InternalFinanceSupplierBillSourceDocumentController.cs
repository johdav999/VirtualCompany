using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Api.ProblemHandling;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("internal/companies/{companyId:guid}/finance/bills/{billId:guid}/source-document")]
[Authorize(Policy = CompanyPolicies.FinanceEdit)]
[RequireCompanyContext]
public sealed class InternalFinanceSupplierBillSourceDocumentController(
    ISupplierBillSourceDocumentService documents,
    FinanceInitializationProblemHandler initializationProblems,
    ILogger<InternalFinanceSupplierBillSourceDocumentController> logger)
    : InternalFinanceControllerBase(initializationProblems, logger)
{
    [HttpGet("choices")]
    public Task<IActionResult> ListAsync(Guid companyId, Guid billId, CancellationToken cancellationToken) =>
        ExecuteSourceActionAsync(async () => Ok(await documents.ListAsync(companyId, billId, cancellationToken)));

    [HttpPost("link")]
    public Task<IActionResult> LinkAsync(Guid companyId, Guid billId, LinkSupplierBillSourceDocumentRequest request,
        CancellationToken cancellationToken) =>
        ExecuteSourceActionAsync(async () =>
        {
            await documents.LinkAsync(companyId, billId, request.DocumentId, ResolveRequiredAccountingActorId(), cancellationToken);
            return NoContent();
        });

    [HttpPost("upload")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(SupplierBillSourceDocumentRules.MaximumPdfBytes + 65536)]
    public Task<IActionResult> UploadAsync(Guid companyId, Guid billId, IFormFile file, CancellationToken cancellationToken) =>
        ExecuteSourceActionAsync(async () =>
        {
            if (file.Length > SupplierBillSourceDocumentRules.MaximumPdfBytes)
                return SourceProblem(StatusCodes.Status413PayloadTooLarge, "bill_source_too_large");
            await using var stream = file.OpenReadStream();
            await documents.UploadAsync(companyId, billId, file.FileName, stream, ResolveRequiredAccountingActorId(), cancellationToken);
            return NoContent();
        });

    private async Task<IActionResult> ExecuteSourceActionAsync(Func<Task<IActionResult>> execute)
    {
        try
        {
            return await execute();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (SupplierBillSourceDocumentException ex)
        {
            var status = ex.Code switch
            {
                "bill_source_bill_not_found" or "bill_source_document_not_found" => StatusCodes.Status404NotFound,
                "bill_source_too_large" => StatusCodes.Status413PayloadTooLarge,
                "bill_source_busy" or "bill_source_already_linked" or "bill_source_accounting_locked" or
                "bill_source_not_ready" or "bill_source_document_unavailable" => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status400BadRequest
            };
            return SourceProblem(status, ex.Code);
        }
        catch (CompanyDocumentValidationException)
        {
            return SourceProblem(StatusCodes.Status400BadRequest, "bill_source_invalid_pdf");
        }
        catch (CompanyDocumentOperationException)
        {
            return SourceProblem(StatusCodes.Status503ServiceUnavailable, "bill_source_storage_failed");
        }
    }

    private ObjectResult SourceProblem(int status, string code) =>
        new(StableProblemDetails.Create(HttpContext, status, code, code, code)) { StatusCode = status };
}
