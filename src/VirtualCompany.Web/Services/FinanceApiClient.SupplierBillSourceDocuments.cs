using System.Net.Http.Headers;
using System.Net.Http.Json;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Web.Services;

public sealed partial class FinanceApiClient
{
    public Task<IReadOnlyList<SupplierBillSourceDocumentChoice>> GetSupplierBillSourceDocumentChoicesAsync(
        Guid companyId, Guid billId, CancellationToken cancellationToken = default) =>
        GetListAsync<SupplierBillSourceDocumentChoice>(companyId, $"{BillSourceDocumentPath(companyId, billId)}/choices", cancellationToken);

    public async Task LinkSupplierBillSourceDocumentAsync(Guid companyId, Guid billId, Guid documentId,
        CancellationToken cancellationToken = default)
    {
        using var content = JsonContent.Create(new LinkSupplierBillSourceDocumentRequest(documentId));
        await SendBillSourceDocumentAsync(companyId, billId, "link", content, cancellationToken);
    }

    public async Task UploadSupplierBillSourceDocumentAsync(Guid companyId, Guid billId, string fileName, Stream stream,
        CancellationToken cancellationToken = default)
    {
        using var form = new MultipartFormDataContent();
        using var file = new StreamContent(stream);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "file", fileName);
        await SendBillSourceDocumentAsync(companyId, billId, "upload", form, cancellationToken);
    }

    private async Task SendBillSourceDocumentAsync(Guid companyId, Guid billId, string action, HttpContent content,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _transport.SendAsync(companyId, HttpMethod.Post,
                $"{BillSourceDocumentPath(companyId, billId)}/{action}", content, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw await CreateExceptionAsync(response, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw CreateNetworkException(ex);
        }
    }

    private static string BillSourceDocumentPath(Guid companyId, Guid billId) =>
        $"internal/companies/{companyId:D}/finance/bills/{billId:D}/source-document";
}
