using VirtualCompany.Application.Mailbox;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Application.Companies;

public interface ITestCompanySupplierBillService
{
    Task<TestCompanySupplierBillSetupDto> SetupAsync(Guid companyId, CancellationToken ct);
    Task<TestCompanySupplierBillRunDto> SendAsync(Guid companyId, SendTestCompanySupplierBillsRequest request, CancellationToken ct);
    Task<IReadOnlyList<TestCompanySupplierBillRunDto>> ListAsync(Guid companyId, CancellationToken ct);
    Task<TestCompanySupplierBillRunDto?> GetAsync(Guid companyId, Guid runId, CancellationToken ct);
    Task<TestCompanySupplierBillRunDto> ObserveAsync(Guid companyId, Guid runId, CancellationToken ct);
    Task<(Stream Content, string FileName)> DownloadAsync(Guid companyId, Guid runId, string stepKey, CancellationToken ct);
}
public sealed record TestCompanySupplierBillRequestedMessage(Guid CompanyId, Guid RunId) { public long ExecutionGeneration { get; init; } }
public interface ITestCompanySupplierBillDispatcher
{ Task ProcessAsync(TestCompanySupplierBillRequestedMessage message, CancellationToken ct); }
// Narrow Mailbox boundary. Existing encrypted Standard Email connections own credentials and endpoint policy.
public interface ITestCompanySupplierMailboxGateway
{
    Task ValidateAsync(Guid companyId, Guid actorId, SendTestCompanySupplierBillsRequest request, CancellationToken ct);
    Task<MailboxSubmissionResult> SubmitAsync(Guid companyId, Guid actorId, SendTestCompanySupplierBillsRequest request,
        string messageId, string invoiceNumber, byte[] pdf, CancellationToken ct);
    Task<string?> FindSentAsync(Guid companyId, SendTestCompanySupplierBillsRequest request, string messageId, CancellationToken ct);
    Task ScanAsync(Guid companyId, Guid receivingConnectionId, CancellationToken ct);
    Task<bool> VerifyReceiptAsync(Guid companyId, Guid receivingConnectionId, string externalMessageId,
        string externalAttachmentId, string messageId, string contentHash, CancellationToken ct);
}
public sealed record TestCompanySupplierInvoice(string Number, string SupplierName, string BuyerName, DateOnly InvoiceDate,
    DateOnly DueDate, string Currency, decimal Quantity, decimal UnitPrice, decimal Net, decimal Tax, decimal Total)
{
    public bool IsDuplicateCopy { get; init; }
    public string? PurchaseReference { get; init; }
    public bool IncludePurchaseReference { get; init; }
    public string? OriginalInvoiceNumber { get; init; }
}
public interface ITestCompanySupplierInvoiceRenderer
{ byte[] Render(TestCompanySupplierInvoice invoice); }
