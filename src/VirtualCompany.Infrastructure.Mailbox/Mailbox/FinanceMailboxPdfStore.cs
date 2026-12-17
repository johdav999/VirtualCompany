using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Workflows;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Infrastructure.Mailbox;

public sealed class FinanceMailboxPdfStore(
    VirtualCompanyDbContext db,
    ICompanyDocumentStorage storage,
    ITrustedCompanyDocumentIngestionService ingestion,
    IDistributedLockProvider locks)
{
    public async Task<bool> IsRetainedAsync(EmailAttachmentSnapshot attachment, CancellationToken cancellationToken)
    {
        var existing = await ReadAsync(attachment, cancellationToken);
        if (existing is null || !FinanceMailboxPdfEvidence.Matches(existing, attachment))
            return false;
        if (NeedsScan(existing))
        {
            await using var lease = await AcquireAsync(attachment, cancellationToken);
            await ScanIfNeededAsync(attachment, cancellationToken);
        }
        return true;
    }

    public async Task RetainAsync(EmailAttachmentSnapshot attachment, byte[] bytes, CancellationToken cancellationToken)
    {
        if (attachment.SourceType != BillSourceType.PdfAttachment ||
            bytes.Length > SupplierBillSourceDocumentRules.MaximumPdfBytes ||
            !bytes.AsSpan().StartsWith("%PDF-"u8) ||
            bytes.AsSpan(Math.Max(0, bytes.Length - 1024)).LastIndexOf("%%EOF"u8) < 0 ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), attachment.ContentHash, StringComparison.OrdinalIgnoreCase))
            return;

        await using var lease = await AcquireAsync(attachment, cancellationToken);
        var existing = await ReadAsync(attachment, cancellationToken);
        if (existing is not null && !FinanceMailboxPdfEvidence.Matches(existing, attachment))
            throw new InvalidOperationException("The saved finance mailbox PDF does not match the selected attachment.");

        if (existing is null)
        {
            var documentId = FinanceMailboxPdfEvidence.DocumentId(attachment.CompanyId, attachment.Id);
            const string pdfType = "application/pdf";
            var fileName = Path.GetFileName(attachment.FileName?.Replace('\\', '/'))?.Trim();
            if (string.IsNullOrWhiteSpace(fileName)) fileName = "supplier-bill.pdf";
            var title = fileName.Length > 200 ? fileName[..200] : fileName;
            using var stream = new MemoryStream(bytes, writable: false);
            var key = $"companies/{attachment.CompanyId:N}/documents/{documentId:N}/source.pdf";
            var stored = await storage.WriteAsync(new(attachment.CompanyId, documentId, key, fileName, pdfType, stream), cancellationToken);
            var document = new CompanyKnowledgeDocument(documentId, attachment.CompanyId, title,
                CompanyKnowledgeDocumentType.Reference, stored.StorageKey, stored.StorageUrl, fileName, pdfType, ".pdf", bytes.Length,
                new()
                {
                    [SupplierBillIntakeAgentTools.SourceDocumentChecksumKey] = JsonValue.Create(attachment.ContentHash),
                    ["mailboxAttachmentSnapshotId"] = JsonValue.Create(attachment.Id.ToString("D"))
                },
                new(attachment.CompanyId, CompanyKnowledgeDocumentAccessScope.CompanyVisibility,
                    new() { ["roles"] = new JsonArray(FinanceAccess.ViewRoles
                        .Order(StringComparer.Ordinal).Select(role => (JsonNode?)JsonValue.Create(role)).ToArray()) }),
                FinanceMailboxPdfEvidence.SourceReference(attachment.Id));
            db.CompanyKnowledgeDocuments.Add(document);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch
            {
                db.Entry(document).State = EntityState.Detached;
                throw;
            }
        }
        await ScanIfNeededAsync(attachment, cancellationToken);
    }

    private async Task ScanIfNeededAsync(EmailAttachmentSnapshot attachment, CancellationToken cancellationToken)
    {
        var document = await ReadAsync(attachment, cancellationToken);
        if (document is null || !FinanceMailboxPdfEvidence.Matches(document, attachment) || !NeedsScan(document))
            return;

        if (document.IngestionStatus == CompanyKnowledgeDocumentIngestionStatus.Failed)
        {
            var failed = await db.CompanyKnowledgeDocuments.IgnoreQueryFilters().SingleAsync(item =>
                item.CompanyId == attachment.CompanyId && item.Id == document.Id, cancellationToken);
            failed.MarkUploaded(failed.StorageKey, failed.StorageUrl);
            await db.SaveChangesAsync(cancellationToken);
        }
        await ingestion.ProcessAsync(attachment.CompanyId, document.Id, requireProductionScanner: true, cancellationToken);
    }

    private static bool NeedsScan(CompanyKnowledgeDocument document) =>
        document.IngestionStatus is CompanyKnowledgeDocumentIngestionStatus.Uploaded or CompanyKnowledgeDocumentIngestionStatus.PendingScan ||
        document.IngestionStatus == CompanyKnowledgeDocumentIngestionStatus.Failed && document.CanRetry;

    private async Task<IDistributedLockHandle> AcquireAsync(EmailAttachmentSnapshot attachment, CancellationToken cancellationToken) =>
        await locks.TryAcquireAsync($"finance-mailbox-pdf:{attachment.CompanyId:N}:{attachment.Id:N}", TimeSpan.FromMinutes(3), cancellationToken)
        ?? throw new InvalidOperationException("This finance mailbox PDF is already being saved.");

    private Task<CompanyKnowledgeDocument?> ReadAsync(EmailAttachmentSnapshot attachment, CancellationToken cancellationToken)
    {
        var documentId = FinanceMailboxPdfEvidence.DocumentId(attachment.CompanyId, attachment.Id);
        return db.CompanyKnowledgeDocuments.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(document => document.CompanyId == attachment.CompanyId && document.Id == documentId, cancellationToken);
    }
}
