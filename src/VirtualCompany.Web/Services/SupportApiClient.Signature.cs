using VirtualCompany.Shared.Contracts.Support;

namespace VirtualCompany.Web.Services;

public sealed partial class SupportApiClient
{
    public Task<SupportSignatureSettings?> ReadSignatureAsync(Guid companyId, CancellationToken ct = default) =>
        GetAsync<SupportSignatureSettings>(companyId, "api/support/settings/signature", false, ct);

    public Task<SupportSignatureSettings> SaveSignatureAsync(Guid companyId, UpdateSupportSignature update, CancellationToken ct = default) =>
        SendAsync<UpdateSupportSignature, SupportSignatureSettings>(companyId, HttpMethod.Put, "api/support/settings/signature", update, ct);
}
