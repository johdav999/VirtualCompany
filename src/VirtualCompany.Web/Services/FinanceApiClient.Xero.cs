using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Web.Services;

public sealed partial class FinanceApiClient
{
    public Task<XeroInvoiceExportStatus?> GetXeroInvoiceExportAsync(Guid companyId, Guid draftId, CancellationToken cancellationToken = default) =>
        GetAsync<XeroInvoiceExportStatus>(companyId, XeroExportRoute(companyId, draftId), allowNotFound: true, cancellationToken);

    public Task<XeroInvoiceExportStatus> RequestXeroInvoiceExportAsync(Guid companyId, Guid draftId, XeroInvoiceExportRequest request, CancellationToken cancellationToken = default)
    {
        EnsureOnlineMutation();
        return SendCompanyScopedAsync<XeroInvoiceExportRequest, XeroInvoiceExportStatus>(companyId, HttpMethod.Post,
            XeroExportRoute(companyId, draftId), request, cancellationToken);
    }

    public Task<XeroInvoiceExportStatus> ReconcileXeroInvoiceExportAsync(Guid companyId, Guid draftId, CancellationToken cancellationToken = default)
    {
        EnsureOnlineMutation();
        return SendCompanyScopedAsync<object, XeroInvoiceExportStatus>(companyId, HttpMethod.Post,
            $"{XeroExportRoute(companyId, draftId)}/reconcile", new { }, cancellationToken);
    }

    private static string XeroExportRoute(Guid companyId, Guid draftId) =>
        $"api/companies/{companyId}/finance/integrations/xero/invoice-drafts/{draftId}/export";
}
