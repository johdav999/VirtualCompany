using VirtualCompany.Shared.Contracts.Support;
namespace VirtualCompany.Web.Services;

public sealed partial class SupportApiClient
{
    public Task<SupportIntakeQueue?> IntakeQueueAsync(Guid company, CancellationToken ct) =>
        GetAsync<SupportIntakeQueue>(company, "api/support/intake/queue", false, ct);
    public Task<SupportIntakeCaseEvidence?> IntakeEvidenceAsync(Guid company, Guid caseId, CancellationToken ct) =>
        GetAsync<SupportIntakeCaseEvidence>(company, $"api/support/intake/cases/{caseId:D}", false, ct);
    public Task<bool> ConfirmSeparateAsync(Guid company, Guid caseId, Guid messageId, CancellationToken ct) =>
        SendAsync<object, bool>(company, HttpMethod.Post, $"api/support/intake/cases/{caseId:D}/messages/{messageId:D}/confirm-separate", new { }, ct);
    public Task<bool> RetryIntakeAsync(Guid company, Guid id, CancellationToken ct) =>
        SendAsync<object, bool>(company, HttpMethod.Post, $"api/support/intake/failures/{id:D}/retry", new { }, ct);
    public async Task<byte[]> DownloadSupportFileAsync(Guid company, Guid caseId, Guid fileId, CancellationToken ct)
    {
        using var r = await _transport.SendAsync(company, HttpMethod.Get, $"api/support/intake/cases/{caseId:D}/files/{fileId:D}", null, ct);
        if (!r.IsSuccessStatusCode) throw await CreateExceptionAsync(r, ct);
        return await r.Content.ReadAsByteArrayAsync(ct);
    }
}
