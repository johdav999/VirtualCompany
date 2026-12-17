using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Support;
namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportIntakeEvidenceService(VirtualCompanyDbContext db, SupportMailAttachmentArchive archive, IAuditEventWriter audit) : ISupportIntakeEvidenceService
{
    internal static IQueryable<SupportMessage> PendingSenderReviews(VirtualCompanyDbContext db, Guid companyId) =>
        db.SupportMessages.AsNoTracking().Where(m => m.CompanyId == companyId && m.ClaimedCaseId != null && m.SenderReviewedUtc == null);

    private IQueryable<SupportSenderReview> Reviews(Guid company, Guid? caseId = null) =>
        PendingSenderReviews(db, company).Where(m => caseId == null || m.SupportCaseId == caseId).OrderBy(m => m.OccurredUtc)
            .Select(m => new SupportSenderReview(m.Id, m.SupportCaseId, m.SupportCase.CaseNumber, m.Sender, m.ClaimedCaseId!.Value));

    private IQueryable<SupportMailAttachment> Files(Guid company, Guid caseId) =>
        db.Set<SupportMailAttachment>().AsNoTracking().Where(a => a.CompanyId == company && db.SupportMessages.Any(m =>
            m.CompanyId == company && m.Id == a.MessageId && m.SupportCaseId == caseId));

    private IQueryable<EmailAttachmentSnapshot> HistoricalFiles(Guid company, Guid caseId) =>
        db.EmailAttachmentSnapshots.AsNoTracking().Where(a => a.CompanyId == company &&
            db.SupportMessages.Any(m => m.CompanyId == company && m.SupportCaseId == caseId && m.EmailMessageSnapshotId == a.EmailMessageSnapshotId &&
                !db.Set<SupportMailAttachment>().Any(f => f.CompanyId == company && f.MessageId == m.Id && f.ProviderId == a.ExternalAttachmentId)));

    public async Task<SupportIntakeCaseEvidence?> CaseAsync(Guid company, Guid caseId, CancellationToken ct)
    {
        if (!await db.SupportCases.AnyAsync(c => c.CompanyId == company && c.Id == caseId, ct)) return null;
        var files = await Files(company, caseId).OrderBy(a => a.FileName).Select(a => new SupportMailFile(a.Id, a.FileName, a.Size)).ToListAsync(ct);
        files.AddRange(await HistoricalFiles(company, caseId).OrderBy(a => a.FileName)
            .Select(a => new SupportMailFile(a.Id, a.FileName ?? "attachment", a.SizeBytes)).ToListAsync(ct));
        return new(files,
            await Reviews(company, caseId).ToListAsync(ct));
    }

    public async Task<SupportIntakeQueue> QueueAsync(Guid company, CancellationToken ct)
    {
        var failures = db.Set<SupportIntakeFailure>().AsNoTracking().Where(f => f.CompanyId == company);
        var issues = await failures.OrderBy(f => f.RetryUtc.HasValue).ThenBy(f => f.UpdatedUtc).Take(20)
            .Select(f => new SupportMailException(f.Id, f.Stage, f.Subject ?? (f.Stage == "intake"
                ? db.EmailMessageSnapshots.Where(s => s.CompanyId == company && s.Id == f.ItemId).Select(s => s.Subject).FirstOrDefault()
                : db.SupportMessages.Where(m => m.CompanyId == company && m.Id == f.ItemId).Select(m => m.SupportCase.Subject).FirstOrDefault()),
                f.Attempts, f.RetryUtc)).ToListAsync(ct);
        var reviews = Reviews(company);
        return new(await reviews.Take(20).ToListAsync(ct), issues, await reviews.CountAsync(ct), await failures.CountAsync(ct));
    }

    public async Task<bool> ConfirmAsync(Guid company, Guid user, Guid caseId, Guid messageId, CancellationToken ct)
    {
        var m = await db.SupportMessages.SingleOrDefaultAsync(x => x.CompanyId == company && x.SupportCaseId == caseId && x.Id == messageId && x.ClaimedCaseId != null, ct);
        if (m == null) return false;
        if (m.SenderReviewedUtc.HasValue) return true;
        m.ConfirmSeparateConversation(DateTime.UtcNow);
        await AuditAsync(company, user, "support.sender.reviewed_separately", m.Id, "Sender review completed. The conversations remain separate.", ct);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> RetryAsync(Guid company, Guid user, Guid id, CancellationToken ct)
    {
        var f = await db.Set<SupportIntakeFailure>().SingleOrDefaultAsync(x => x.CompanyId == company && x.Id == id, ct);
        if (f is null) return false;
        if (f.Attempts == 0) return true;
        f.Retry(DateTime.UtcNow);
        await AuditAsync(company, user, "support.mail.retry_requested", id, "Operator requested another mailbox processing attempt.", ct);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<MailboxAttachmentContent?> DownloadAsync(Guid company, Guid user, Guid caseId, Guid fileId, CancellationToken ct)
    {
        var a = await Files(company, caseId).SingleOrDefaultAsync(x => x.Id == fileId, ct);
        if (a == null)
        {
            if (await HistoricalFiles(company, caseId).AnyAsync(f => f.Id == fileId, ct))
                throw new SupportEvidenceUnavailableException("pending");
            return null;
        }
        var content = await archive.ReadAsync(a, ct);
        await AuditAsync(company, user, "support.attachment.downloaded", fileId, "Support attachment retrieved.", ct);
        return content with { FileName = a.FileName };
    }

    private Task AuditAsync(Guid company, Guid user, string action, Guid id, string summary, CancellationToken ct) =>
        audit.WriteAsync(new(company, AuditActorTypes.Human, user, action, "support_intake", id.ToString("D"),
            AuditEventOutcomes.Succeeded, summary, ["support"]), ct);
}
