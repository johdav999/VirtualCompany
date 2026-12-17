namespace VirtualCompany.Web.Services;

public static class CustomerInvoiceSourcePdfEndpoint
{
    public static string Path(Guid companyId, Guid invoiceId) =>
        $"/finance/invoice-source/{companyId:D}/{invoiceId:D}/invoice.pdf";

    public static void MapCustomerInvoiceSourcePdf(this WebApplication app) =>
        app.MapGet("/finance/invoice-source/{companyId:guid}/{invoiceId:guid}/invoice.pdf",
            async (Guid companyId, Guid invoiceId, ICompanyApiTransport transport, HttpContext context, CancellationToken cancellationToken) =>
            {
                using var source = await transport.SendStreamingAsync(companyId, HttpMethod.Get,
                    $"internal/companies/{companyId:D}/finance/invoices/{invoiceId:D}/source-document/content",
                    null, null, cancellationToken);
                context.Response.StatusCode = (int)source.StatusCode;
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers.XContentTypeOptions = "nosniff";
                if (!source.IsSuccessStatusCode)
                    return;
                if (source.Content.Headers.ContentType?.MediaType != "application/pdf")
                {
                    context.Response.StatusCode = StatusCodes.Status502BadGateway;
                    return;
                }

                context.Response.ContentType = "application/pdf";
                context.Response.ContentLength = source.Content.Headers.ContentLength;
                await source.Content.CopyToAsync(context.Response.Body, cancellationToken);
            });
}
