namespace VirtualCompany.Shared.Contracts.Finance;

public sealed record SupplierBillSourceDocumentChoice(Guid Id, string Title, string FileName);

public sealed record LinkSupplierBillSourceDocumentRequest(Guid DocumentId);

public static class SupplierBillSourceDocumentRules
{
    public const int MaximumPdfBytes = 10 * 1024 * 1024;
}
