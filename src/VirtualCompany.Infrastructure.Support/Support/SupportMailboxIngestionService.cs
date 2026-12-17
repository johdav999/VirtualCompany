using System.Data;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportMailboxIngestionService(
    VirtualCompanyDbContext db, ISupportCaseService cases, ISupportTriageService triage, SupportMailAttachmentArchive? archive = null) : ISupportMailboxIngestionService
{
    private static readonly Regex CaseReference = new(@"\bSUP-[0-9]{8}-[0-9]{4,}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public async Task<SupportMailboxIngestionResult> IngestMessageAsync(Guid companyId, SupportMailboxMessageInput input, CancellationToken ct)
    {
        var result = db.Database.CurrentTransaction is not null ? await IngestAsync(companyId, input, ct) :
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            try
            {
                var ingested = await IngestAsync(companyId, input, ct);
                await tx.CommitAsync(ct);
                return ingested;
            }
            catch
            {
                // A failed attempt can have saved provisional case rows inside this transaction.
                db.ChangeTracker.Clear();
                throw;
            }
        });
        if (archive is not null) await archive.CaptureAsync(companyId, result.SupportMessageId, ct);
        return result;
    }

    private async Task<SupportMailboxIngestionResult> IngestAsync(Guid companyId, SupportMailboxMessageInput input, CancellationToken ct)
    {
        string? legacyAddress = null;
        if (input.MailboxConnectionId is Guid mailbox)
        {
            var supportMailboxes = db.MailboxConnections.Where(m => m.CompanyId == companyId && m.Purpose == MailboxPurpose.Support);
            var address = await supportMailboxes.Where(m => m.Id == mailbox).Select(m => m.EmailAddress).SingleOrDefaultAsync(ct)
                ?? throw new SupportValidationException(new Dictionary<string, string[]> { ["mailbox"] = ["Invalid support mailbox."] });
            if (await supportMailboxes.CountAsync(m => m.EmailAddress == address, ct) == 1) legacyAddress = address.ToLowerInvariant();
        }
        if (input.EmailMessageSnapshotId is Guid snapshot && !await db.EmailMessageSnapshots.AnyAsync(x =>
                x.Id == snapshot && x.CompanyId == companyId && x.MailboxConnectionId == input.MailboxConnectionId &&
                x.ExternalMessageId == input.ProviderMessageId, ct))
            throw new SupportValidationException(new Dictionary<string, string[]> { ["message"] = ["Invalid mailbox message."] });

        var recipient = input.RecipientEmail?.Trim().ToLowerInvariant();
        var mail = db.SupportMessages.Where(x => x.CompanyId == companyId && x.Channel == "email" &&
            x.Direction == SupportMessageDirections.Inbound && ((input.MailboxConnectionId != null && x.MailboxConnectionId == input.MailboxConnectionId) ||
                (x.MailboxConnectionId == null && x.EmailMessageSnapshotId == null && ((legacyAddress != null && x.Recipient != null && x.Recipient.ToLower() == legacyAddress) ||
                    (input.MailboxConnectionId == null && (x.Recipient == null ? null : x.Recipient.ToLower()) == recipient))) ||
                (x.MailboxConnectionId == null && db.EmailMessageSnapshots.Any(s => s.CompanyId == companyId &&
                    s.Id == x.EmailMessageSnapshotId && s.MailboxConnectionId == input.MailboxConnectionId))));
        var existing = await mail.FirstOrDefaultAsync(x => (input.ProviderMessageId != null && x.ProviderMessageId == input.ProviderMessageId)
            || (input.EmailMessageSnapshotId != null && x.EmailMessageSnapshotId == input.EmailMessageSnapshotId), ct);
        if (existing is not null)
        {
            if (input.EmailMessageSnapshotId.HasValue) existing.LinkSnapshot(input.EmailMessageSnapshotId.Value);
            if (input.MailboxConnectionId.HasValue) existing.LinkMailbox(input.MailboxConnectionId.Value);
            await AddAttachmentsAsync(companyId, existing.Id, input.Attachments, ct);
            await db.SaveChangesAsync(ct);
            return new(existing.SupportCaseId, existing.Id, false, true);
        }

        var subject = string.IsNullOrWhiteSpace(input.Subject) ? "Support" : input.Subject.Trim();
        var body = string.IsNullOrWhiteSpace(input.Body) ? subject : input.Body;
        var sender = input.SenderEmail.Trim().ToLowerInvariant();
        var number = CaseReference.Match(subject);
        Guid? claimed = number.Success ? await db.SupportCases.Where(x => x.CompanyId == companyId && x.CaseNumber == number.Value.ToUpper())
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct) : null;
        var threads = mail.Where(x => input.ProviderThreadId != null && x.ProviderThreadId == input.ProviderThreadId);
        var knownThread = await threads.Where(x => x.Sender.ToLower() == sender).OrderByDescending(x => x.OccurredUtc)
            .Select(x => (Guid?)x.SupportCaseId).FirstOrDefaultAsync(ct);
        var threadClaim = await threads.OrderBy(x => x.OccurredUtc).Select(x => (Guid?)x.SupportCaseId).FirstOrDefaultAsync(ct);
        var verifiedNumber = claimed.HasValue && await mail.AnyAsync(x => x.SupportCaseId == claimed && x.Sender.ToLower() == sender, ct);
        Guid? destination = knownThread;
        if (destination is null && verifiedNumber && (threadClaim is null || threadClaim == claimed)) destination = claimed;
        var disputed = destination is null ? claimed ?? threadClaim : null;
        var created = destination is null;
        if (created)
        {
            var detail = await cases.CreateCaseAsync(companyId, Guid.Empty, new CreateSupportCaseRequest(
                subject[..Math.Min(subject.Length, 240)], body[..Math.Min(body.Length, 1000)], "Email"), ct);
            destination = detail.Id;
        }
        var supportCase = await db.SupportCases.SingleAsync(x => x.CompanyId == companyId && x.Id == destination, ct);
        var message = new SupportMessage(Guid.NewGuid(), companyId, supportCase.Id, SupportMessageDirections.Inbound, "email",
            input.SenderEmail, input.RecipientEmail, body, input.OccurredUtc, input.EmailMessageSnapshotId,
            input.ProviderMessageId, input.ProviderThreadId, mailboxConnectionId: input.MailboxConnectionId, claimedCaseId: disputed);
        db.SupportMessages.Add(message);
        await AddAttachmentsAsync(companyId, message.Id, input.Attachments, ct);
        supportCase.MarkCustomerMessage(input.OccurredUtc);
        supportCase.LinkProviderMessage(input.ProviderThreadId ?? supportCase.ProviderThreadId, input.ProviderMessageId);
        db.SupportCaseEvents.Add(new SupportCaseEvent(Guid.NewGuid(), companyId, supportCase.Id, SupportCaseEventTypes.MessageReceived,
            "Customer message received.", AuditActorTypes.System, null, input.OccurredUtc));
        await db.SaveChangesAsync(ct);
        if (!disputed.HasValue) await triage.TriageAsync(companyId, Guid.Empty, supportCase.Id, ct);
        return new(supportCase.Id, message.Id, created, false);
    }

    private async Task AddAttachmentsAsync(Guid companyId, Guid messageId, IReadOnlyList<SupportMailboxAttachmentInput>? incoming, CancellationToken ct)
    {
        if (incoming is not { Count: > 0 }) return;
        var existing = (await db.Set<SupportMailAttachment>().Where(x => x.CompanyId == companyId && x.MessageId == messageId)
            .Select(x => x.ProviderId).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        foreach (var item in incoming)
        {
            if (string.IsNullOrWhiteSpace(item.ProviderId) || !existing.Add(item.ProviderId)) continue;
            var name = Path.GetFileName(item.FileName.Replace('\\', '/'));
            db.Add(new SupportMailAttachment(companyId, messageId, item.ProviderId, string.IsNullOrWhiteSpace(name) ? "attachment" : name, item.Size));
        }
    }
}
