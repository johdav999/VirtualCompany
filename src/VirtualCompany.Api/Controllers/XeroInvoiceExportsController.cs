using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Infrastructure.Finance;
using System.Globalization;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Api.Controllers;

[ApiController, RequireCompanyContext]
[Route("api/companies/{companyId:guid}/finance/integrations/xero/invoice-drafts/{draftId:guid}/export")]
public sealed class XeroInvoiceExportsController(IXeroInvoiceExportService exports, ICompanyContextAccessor context) : ControllerBase
{
    [HttpPost, Authorize(Policy = CompanyPolicies.CompanyAdmin)]
    public async Task<ActionResult<XeroInvoiceExportStatus>> RequestAsync(Guid companyId, Guid draftId, XeroInvoiceExportRequest request, CancellationToken ct) =>
        await ExecuteAsync(() => exports.RequestAsync(companyId, draftId, Actor(), request, ct));

    [HttpGet, Authorize(Policy = CompanyPolicies.FinanceView)]
    public async Task<ActionResult<XeroInvoiceExportStatus>> StatusAsync(Guid companyId, Guid draftId, CancellationToken ct) =>
        await exports.StatusAsync(companyId, draftId, ct) is { } status ? Ok(status) : NotFound();

    [HttpPost("reconcile"), Authorize(Policy = CompanyPolicies.CompanyAdmin)]
    public async Task<ActionResult<XeroInvoiceExportStatus>> ReconcileAsync(Guid companyId, Guid draftId, CancellationToken ct) =>
        await ExecuteAsync(() => exports.ReconcileAsync(companyId, draftId, Actor(), ct));

    private Guid Actor() => context.UserId ?? throw new UnauthorizedAccessException();

    private async Task<ActionResult<XeroInvoiceExportStatus>> ExecuteAsync(Func<Task<XeroInvoiceExportStatus>> operation)
    {
        try { return Ok(await operation()); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (ArgumentException) { return Error(400, "Enter a Xero contact ID and a sales account code of up to ten characters.", "Ange ett kontakt-ID i Xero och en försäljningskontokod med högst tio tecken.", "Introduzca un identificador de contacto de Xero y un código de cuenta de ventas de hasta diez caracteres."); }
        catch (XeroConnectionException ex) { return Problem(detail: ex.Message, statusCode: 409); }
        catch (FortnoxApiException) { return Error(409, "Check the accounting authority for the invoice date. An internal-ledger period requires an issued invoice.", "Kontrollera bokföringsansvaret för fakturadatumet. En period med intern huvudbok kräver en utfärdad faktura.", "Compruebe quién lleva la contabilidad en la fecha de la factura. Los periodos con contabilidad interna requieren una factura emitida."); }
        catch (InvalidOperationException ex) when (ex.Message is "xero_export_review_changed" or "xero_export_source_changed")
        { return Error(409, "Refresh the saved invoice and review its current amounts before exporting.", "Uppdatera den sparade fakturan och granska de aktuella beloppen före export.", "Actualice la factura guardada y revise los importes antes de exportarla."); }
        catch (InvalidOperationException ex) when (ex.Message == "xero_export_review_size")
        { return Error(409, "The invoice exceeds the export review size limit.", "Fakturan överskrider storleksgränsen för exportgranskning.", "La factura supera el límite de tamaño para la revisión de la exportación."); }
        catch (InvalidOperationException)
        { return Error(409, "Check the original Xero connection and the saved invoice. Export supports GBP sales invoices with the domestic UK 20% VAT rule and no calculation blockers.", "Kontrollera den ursprungliga Xero-anslutningen och den sparade fakturan. Exporten stöder kundfakturor i GBP med brittisk inrikesmoms på 20 % och utan beräkningshinder.", "Compruebe la conexión original con Xero y la factura guardada. La exportación admite facturas de venta en GBP sujetas al IVA nacional británico del 20 % y sin errores de cálculo pendientes."); }
        catch (HttpRequestException)
        { return Error(502, "Xero could not be reached. Check the connection and try again.", "Det gick inte att nå Xero. Kontrollera anslutningen och försök igen.", "No se ha podido conectar con Xero. Compruebe la conexión y vuelva a intentarlo."); }
    }

    private ObjectResult Error(int status, string english, string swedish, string spanish) =>
        Problem(detail: CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch { "es" => spanish, "sv" => swedish, _ => english }, statusCode: status);
}
