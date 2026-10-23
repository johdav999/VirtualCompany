using System.Collections.Concurrent;
using System.Security.Cryptography;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Mailbox;

namespace VirtualCompany.Api.Tests;
public sealed class SupplierBillTransport : IMailboxTransport
{
    public string TransportKey => "mailkit";
    public ConcurrentQueue<MailboxOutboundMessage> Sent { get; } = new();
    public bool LoseResponse, Deliver = true, HideAttachment;
    public int SendCount;
    private readonly DateTime receivedUtc = DateTime.UtcNow;
    private static MailboxTransportFolder Folder => new("INBOX", "Inbox", true, false, true, false, false);
    public Task<MailboxTransportHealthResult> TestAsync(MailboxTransportContext c, CancellationToken ct) => Task.FromResult(new MailboxTransportHealthResult(true, true, c.EmailAddress, MailboxCapability.ReadMessages | MailboxCapability.SendMessages, [Folder]));
    public Task<IReadOnlyList<MailboxTransportFolder>> ListFoldersAsync(MailboxTransportContext c, CancellationToken ct) => Task.FromResult<IReadOnlyList<MailboxTransportFolder>>([Folder]);
    public Task<MailboxIncrementalPage> ReadIncrementalAsync(MailboxTransportContext c, MailboxIncrementalQuery q, CancellationToken ct)
    {
        var messages = !Deliver || c.EmailAddress != "receiver@example.invalid" ? [] : Sent.Select((m, index) => new MailboxMessageSummary($"INBOX.{index + 1}", m.Subject, m.PlainTextBody, m.PlainTextBody,
            m.Attachments.Select(x => x.FileName).ToArray(), m.FromAddress, "Fictional supplier", receivedUtc, "INBOX", "Inbox", null,
            m.Attachments.Select(x => new MailboxAttachmentSummary("1", x.FileName, x.MimeType, x.Content.Length, Convert.ToHexString(SHA256.HashData(x.Content)))).ToArray())).ToArray();
        return Task.FromResult(new MailboxIncrementalPage("INBOX", 1, messages.Length, null, messages, false));
    }
    private MailboxOutboundMessage Message(string id) => Sent.ToArray()[int.Parse(StandardMailboxMessageReference.WithoutUidValidity(id).Split('.').Last()) - 1];
    public Task<MailboxInboundMessage> GetMessageAsync(MailboxTransportContext c, MailboxMessageFetchRequest r, CancellationToken ct)
    { var m = Message(r.MessageId); return Task.FromResult(new MailboxInboundMessage(r.MessageId, null, m.MessageId, m.Subject, m.PlainTextBody, null, new(m.FromAddress, "Supplier"), [new(c.EmailAddress, null)], DateTime.UtcNow, new Dictionary<string, string>())); }
    public Task<MailboxAttachmentContent?> GetAttachmentAsync(MailboxTransportContext c, MailboxAttachmentFetchRequest r, CancellationToken ct)
    { var a = Message(r.MessageId).Attachments.Single(); return Task.FromResult<MailboxAttachmentContent?>(HideAttachment ? null : new("1", a.FileName, a.MimeType, a.Content)); }
    public Task<MailboxSubmissionResult> CreateDraftAsync(MailboxTransportContext c, MailboxOutboundMessage m, CancellationToken ct) => throw new NotSupportedException();
    public Task<MailboxSubmissionResult> SendAsync(MailboxTransportContext c, MailboxOutboundMessage m, CancellationToken ct)
    { Interlocked.Increment(ref SendCount); Sent.Enqueue(m); if (LoseResponse) throw new HttpRequestException("Controlled lost response after submission."); return Task.FromResult(new MailboxSubmissionResult(MailboxSubmissionOutcome.Accepted, m.MessageId, "controlled-submission", null, null)); }
    public Task<string?> FindSentMessageAsync(MailboxTransportContext c, string id, CancellationToken ct) => Task.FromResult<string?>(null);
}

