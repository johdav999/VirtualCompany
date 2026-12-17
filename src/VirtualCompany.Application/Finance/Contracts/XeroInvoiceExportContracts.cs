using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Application.Finance;

public interface IXeroInvoiceExportService
{
    Task<XeroInvoiceExportStatus> RequestAsync(Guid companyId, Guid draftId, Guid actorId, XeroInvoiceExportRequest input, CancellationToken ct);
    Task<XeroInvoiceExportStatus?> StatusAsync(Guid companyId, Guid draftId, CancellationToken ct);
    Task<XeroInvoiceExportStatus> ReconcileAsync(Guid companyId, Guid draftId, Guid actorId, CancellationToken ct);
    Task DispatchAsync(Guid companyId, Guid writeId, Guid approvalId, CancellationToken ct);
}

public sealed record XeroDraftExportMessage(Guid CompanyId, Guid WriteId, Guid ApprovalId)
{
    public const string Topic = "finance.xero.draft_export_approved";
}
