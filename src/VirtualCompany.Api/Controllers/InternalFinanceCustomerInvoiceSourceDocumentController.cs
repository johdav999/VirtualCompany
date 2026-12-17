using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Api.ProblemHandling;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Tenancy;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("internal/companies/{companyId:guid}/finance/invoices/{invoiceId:guid}/source-document")]
[Authorize(Policy = CompanyPolicies.FinanceView)]
[RequireCompanyContext]
public sealed class InternalFinanceCustomerInvoiceSourceDocumentController(
    ICustomerInvoiceSourceDocumentService documents,
    IWebHostEnvironment environment,
    FinanceInitializationProblemHandler initializationProblems,
    ILogger<InternalFinanceCustomerInvoiceSourceDocumentController> logger)
    : InternalFinanceControllerBase(initializationProblems, logger)
{
    [HttpGet("content")]
    public async Task<IActionResult> OpenAsync(Guid companyId, Guid invoiceId, CancellationToken cancellationToken)
    {
        try
        {
            var pdf = await documents.OpenAsync(companyId, invoiceId, cancellationToken);
            if (pdf is null)
                return NotFound();

            Response.Headers.CacheControl = "no-store";
            Response.Headers.XContentTypeOptions = "nosniff";
            return File(pdf, "application/pdf");
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (FileNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpPost("import")]
    [Authorize(Policy = CompanyPolicies.FinanceEdit)]
    public Task<IActionResult> ImportAsync(Guid companyId, Guid invoiceId, CancellationToken cancellationToken) =>
        LinkAsync(() => documents.ImportAsync(companyId, invoiceId, ResolveRequiredAccountingActorId(), cancellationToken));

    [HttpPost("upload")]
    [Authorize(Policy = CompanyPolicies.FinanceEdit)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(CustomerInvoiceSourceDocumentEvidence.MaximumPdfBytes + 65536)]
    public async Task<IActionResult> UploadAsync(Guid companyId, Guid invoiceId, IFormFile file,
        [FromForm] bool testCopy, CancellationToken cancellationToken)
    {
        if (testCopy && !environment.IsDevelopment())
            return Forbid();
        if (file.Length > CustomerInvoiceSourceDocumentEvidence.MaximumPdfBytes)
            return SourceProblem(StatusCodes.Status413PayloadTooLarge, "customer_invoice_pdf_too_large");

        await using var content = file.OpenReadStream();
        return await LinkAsync(() => documents.AttachAsync(companyId, invoiceId,
            ResolveRequiredAccountingActorId(), content, testCopy, cancellationToken));
    }

    private async Task<IActionResult> LinkAsync(Func<Task> link)
    {
        try
        {
            await link();
            return NoContent();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (CustomerInvoiceSourceDocumentException exception)
        {
            var status = exception.Code switch
            {
                "customer_invoice_pdf_invoice_not_found" => StatusCodes.Status404NotFound,
                "customer_invoice_pdf_busy" => StatusCodes.Status409Conflict,
                "customer_invoice_pdf_provider_failed" => StatusCodes.Status502BadGateway,
                _ => StatusCodes.Status400BadRequest
            };
            return SourceProblem(status, exception.Code);
        }
        catch (CompanyDocumentValidationException)
        {
            return SourceProblem(StatusCodes.Status400BadRequest, "customer_invoice_pdf_invalid");
        }
        catch (CompanyDocumentOperationException)
        {
            return SourceProblem(StatusCodes.Status503ServiceUnavailable, "customer_invoice_pdf_storage_failed");
        }
    }

    private ObjectResult SourceProblem(int status, string code) =>
        new(StableProblemDetails.Create(HttpContext, status, code, code, code)) { StatusCode = status };
}
