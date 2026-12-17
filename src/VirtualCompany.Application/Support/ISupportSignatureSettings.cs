using VirtualCompany.Shared.Contracts.Support;

namespace VirtualCompany.Application.Support;

public interface ISupportSignatureSettings
{
    Task<SupportSignatureSettings> ReadAsync(Guid companyId, CancellationToken ct);
    Task<SupportSignatureSettings> SaveAsync(Guid companyId, Guid actor, UpdateSupportSignature update, CancellationToken ct);
}
