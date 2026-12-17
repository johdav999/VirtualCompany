using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportMailAttachmentArchive(VirtualCompanyDbContext db, ISupportMailboxEvidenceReader mailbox,
    ICompanyDocumentStorage storage, ICompanyDocumentVirusScanner scanner)
{
    public async Task CaptureAsync(Guid company, Guid messageId, CancellationToken ct)
    {
        var files = await db.Set<SupportMailAttachment>().Where(f => f.CompanyId == company && f.MessageId == messageId && f.ContentSha256 == null).ToListAsync(ct);
        if (files.Count == 0) return;
        var m = await db.SupportMessages.AsNoTracking().SingleAsync(x => x.CompanyId == company && x.Id == messageId, ct);
        var connection = m.MailboxConnectionId ?? await db.EmailMessageSnapshots.Where(s => s.CompanyId == company &&
            s.Id == m.EmailMessageSnapshotId).Select(s => (Guid?)s.MailboxConnectionId).SingleOrDefaultAsync(ct);
        if (!connection.HasValue || m.ProviderMessageId is null) throw new InvalidOperationException("The attachment has no original support mailbox.");
        foreach (var f in files)
        {
            var content = await mailbox.AttachmentAsync(company, connection.Value, new(m.ProviderMessageId, f.ProviderId, f.FileName), ct)
                ?? throw new InvalidOperationException("The mailbox attachment is unavailable.");
            var digest = Convert.ToHexString(SHA256.HashData(content.Content));
            using var stream = new MemoryStream(content.Content, writable: false);
            await storage.WriteAsync(new(company, f.Id, Key(f, digest), f.FileName, "application/octet-stream", stream), ct);
            f.ConfirmContent(digest, stream.Length);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<MailboxAttachmentContent> ReadAsync(SupportMailAttachment f, CancellationToken ct)
    {
        if (f.ContentSha256 == null) throw new SupportEvidenceUnavailableException("pending");
        var key = Key(f, f.ContentSha256);
        var scan = await scanner.ScanAsync(new(f.CompanyId, f.Id, key, null, f.FileName, "application/octet-stream", f.Size ?? 0,
            new Dictionary<string, System.Text.Json.Nodes.JsonNode?>()), ct);
        if (scan.Outcome != CompanyDocumentVirusScanOutcome.Clean)
            throw new SupportEvidenceUnavailableException(scan.Outcome == CompanyDocumentVirusScanOutcome.Blocked ? "blocked" : "scan_unavailable");
        await using var stored = await storage.OpenReadAsync(key, ct);
        using var buffer = new MemoryStream();
        await stored.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        if (bytes.LongLength != f.Size || Convert.ToHexString(SHA256.HashData(bytes)) != f.ContentSha256)
            throw new SupportEvidenceUnavailableException("unavailable");
        return new(f.ProviderId, f.FileName, "application/octet-stream", bytes);
    }

    private static string Key(SupportMailAttachment file, string digest) =>
        $"companies/{file.CompanyId:N}/support/attachments/{file.Id:N}/{digest}";
}
