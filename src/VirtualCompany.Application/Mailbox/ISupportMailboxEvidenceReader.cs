namespace VirtualCompany.Application.Mailbox;

public interface ISupportMailboxEvidenceReader
{
    Task<MailboxInboundMessage> MessageAsync(Guid company, Guid connection, string messageId, CancellationToken ct);
    Task<MailboxAttachmentContent?> AttachmentAsync(Guid company, Guid connection, MailboxAttachmentFetchRequest request, CancellationToken ct);
}
