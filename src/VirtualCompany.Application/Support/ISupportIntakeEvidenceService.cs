using VirtualCompany.Application.Mailbox;
using VirtualCompany.Shared.Contracts.Support;
namespace VirtualCompany.Application.Support;

public interface ISupportIntakeEvidenceService
{
    Task<SupportIntakeCaseEvidence?> CaseAsync(Guid company, Guid caseId, CancellationToken ct);
    Task<SupportIntakeQueue> QueueAsync(Guid company, CancellationToken ct);
    Task<bool> ConfirmAsync(Guid company, Guid user, Guid caseId, Guid messageId, CancellationToken ct);
    Task<bool> RetryAsync(Guid company, Guid user, Guid failureId, CancellationToken ct);
    Task<MailboxAttachmentContent?> DownloadAsync(Guid company, Guid user, Guid caseId, Guid fileId, CancellationToken ct);
}
public sealed class SupportEvidenceUnavailableException(string code) : Exception("The requested support attachment is unavailable.")
{
    public string Code { get; } = code;
}
