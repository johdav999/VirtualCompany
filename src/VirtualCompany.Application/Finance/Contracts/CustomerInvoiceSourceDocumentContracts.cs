namespace VirtualCompany.Application.Finance;

public interface ICustomerInvoiceSourceDocumentService
{
    Task ImportAsync(Guid companyId, Guid invoiceId, Guid actorUserId, CancellationToken cancellationToken);
    Task AttachAsync(Guid companyId, Guid invoiceId, Guid actorUserId, Stream content, bool testCopy, CancellationToken cancellationToken);
    Task<Stream?> OpenAsync(Guid companyId, Guid invoiceId, CancellationToken cancellationToken);
}

public sealed class CustomerInvoiceSourceDocumentException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

public static class CustomerInvoiceSourceDocumentEvidence
{
    public const string TestCopyMetadataKey = "customer_invoice_test_copy";
    public const string TestCopyAccessState = "test_copy";
    public const int MaximumPdfBytes = 10 * 1024 * 1024;
}
