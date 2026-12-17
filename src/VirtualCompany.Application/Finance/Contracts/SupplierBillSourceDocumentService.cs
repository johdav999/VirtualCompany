using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Application.Finance;

public interface ISupplierBillSourceDocumentService
{
    Task<IReadOnlyList<SupplierBillSourceDocumentChoice>> ListAsync(Guid companyId, Guid billId, CancellationToken cancellationToken);

    Task LinkAsync(Guid companyId, Guid billId, Guid documentId, Guid actorUserId, CancellationToken cancellationToken);

    Task UploadAsync(Guid companyId, Guid billId, string fileName, Stream stream, Guid actorUserId, CancellationToken cancellationToken);
}

public sealed class SupplierBillSourceDocumentException(string code) : Exception(code)
{
    public string Code { get; } = code;
}
