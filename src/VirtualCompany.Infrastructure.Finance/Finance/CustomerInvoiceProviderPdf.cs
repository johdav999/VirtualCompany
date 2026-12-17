using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class CustomerInvoiceProviderPdf(IFortnoxApiClient fortnox, XeroOAuthService xeroOAuth,
    XeroAccountingReadClient xero, IHttpClientFactory clients,
    [FromKeyedServices(FinanceIntegrationProviderKeys.Spiris)] IFinanceIntegrationOAuthService spirisOAuth)
{
    internal const string SpirisPdfClient = "Spiris.CustomerInvoicePdf";

    public async Task<byte[]> FetchAsync(FinanceExternalReference reference, Guid actorUserId, CancellationToken cancellationToken)
    {
        switch (reference.ProviderKey)
        {
            case FinanceIntegrationProviderKeys.Fortnox:
                return await fortnox.GetInvoicePdfAsync(new(reference.CompanyId, reference.ConnectionId, ActorUserId: actorUserId),
                    string.IsNullOrWhiteSpace(reference.ExternalNumber) ? reference.ExternalId : reference.ExternalNumber,
                    cancellationToken);
            case FinanceIntegrationProviderKeys.Xero when Guid.TryParse(reference.ExternalId, out var xeroId):
                var session = await xeroOAuth.GetSessionAsync(reference.CompanyId, reference.ConnectionId, cancellationToken);
                return await xero.GetInvoicePdfAsync(session, xeroId, cancellationToken);
            case FinanceIntegrationProviderKeys.Spiris when Guid.TryParse(reference.ExternalId, out var spirisId):
                return await FetchSpirisAsync(reference, spirisId, cancellationToken);
            default:
                throw new CustomerInvoiceSourceDocumentException("customer_invoice_pdf_no_reference");
        }
    }

    private async Task<byte[]> FetchSpirisAsync(FinanceExternalReference reference, Guid invoiceId, CancellationToken cancellationToken)
    {
        var token = await spirisOAuth.GetValidAccessTokenAsync(new(reference.ProviderKey, reference.CompanyId, reference.ConnectionId), cancellationToken);
        if (!token.Succeeded || string.IsNullOrWhiteSpace(token.AccessToken))
            throw new CustomerInvoiceSourceDocumentException("customer_invoice_pdf_provider_access");

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{SpirisOAuthService.ApiBaseUrl}customerinvoices/{invoiceId:D}/pdf");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        using var client = clients.CreateClient(SpirisPdfClient);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        // This endpoint returns storage metadata. Limit it before parsing and never forward the OAuth token to storage.
        await response.Content.LoadIntoBufferAsync(65536, cancellationToken);
        using var result = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
        if (result.RootElement.ValueKind != JsonValueKind.Object)
            throw new CustomerInvoiceSourceDocumentException("customer_invoice_pdf_invalid");
        if (!result.RootElement.TryGetProperty("TemporaryUrl", out var url))
            result.RootElement.TryGetProperty("Url", out url);
        if (url.ValueKind != JsonValueKind.String || !IsSpirisPdfUrl(url.GetString(), out var downloadUri))
            throw new CustomerInvoiceSourceDocumentException("customer_invoice_pdf_invalid");

        using var download = await client.GetAsync(downloadUri!, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        download.EnsureSuccessStatusCode();
        await using var pdf = await download.Content.ReadAsStreamAsync(cancellationToken);
        return await CustomerInvoicePdf.ReadAsync(pdf, cancellationToken);
    }

    private static bool IsSpirisPdfUrl(string? value, out Uri? uri) =>
        Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme == "https" && uri.IsDefaultPort &&
        string.IsNullOrEmpty(uri.UserInfo) &&
        (uri.Host == "apistorage.vismaonline.com" && uri.AbsolutePath.StartsWith("/v3/temp/fileanonymous/", StringComparison.Ordinal) ||
         (uri.Host is "eaccountingstoragese.vismaonline.com" or "eaccountingstorageno.vismaonline.com" or
             "eaccountingstoragenl.vismaonline.com" or "eaccountingstoragefi.vismaonline.com") &&
         uri.AbsolutePath.StartsWith("/temp/fileanonymous/", StringComparison.Ordinal));
}
