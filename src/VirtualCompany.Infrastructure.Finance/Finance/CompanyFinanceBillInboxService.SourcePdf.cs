using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class CompanyFinanceBillInboxService
{
    private const int MaximumMailboxPdfBytes = 10 * 1024 * 1024;
    private const string PdfMediaType = "application/pdf";

    public async Task<SupplierBillMailboxPdfLinkReceipt> LinkAgentSourcePdfAsync(
        LinkSupplierBillMailboxPdfCommand command, CancellationToken cancellationToken)
    {
        EnsureTenant(command.CompanyId);
        if (command.ActorUserId == Guid.Empty || command.OriginatingApprovalId == Guid.Empty ||
            command.AttachmentSnapshotId == Guid.Empty || !IsSha256(command.ExpectedSourceSha256))
            throw new InvalidOperationException("The selected source PDF requires an exact attachment and approval.");
        var review = await ReadAgentReviewAsync(new(command.CompanyId, command.InboxItemId), cancellationToken)
            ?? throw new KeyNotFoundException("Supplier bill inbox item was not found.");
        if (review.OperationalBillId is not Guid billId || review.Status is not
            (FinanceBillInboxStatuses.Approved or FinanceBillInboxStatuses.SentToPaymentExported))
            throw new InvalidOperationException("business_approval_required");
        if (review.SourcePdf is not { } pdf || pdf.AttachmentSnapshotId != command.AttachmentSnapshotId ||
            !string.Equals(pdf.Sha256, command.ExpectedSourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("source_pdf_checksum_required");

        var hash = command.ExpectedSourceSha256.ToUpperInvariant();
        var sourceReference = $"finance-inbox:{command.InboxItemId:N}:attachment:{pdf.AttachmentSnapshotId:N}";
        var documentId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{command.CompanyId:N}/{billId:N}/{sourceReference}/{hash}")).AsSpan(0, 16));
        var retainedDocumentId = FinanceMailboxPdfEvidence.DocumentId(command.CompanyId, pdf.AttachmentSnapshotId);
        if (pdf.DocumentId != documentId &&
            await ReadMailboxPdfDocumentAsync(command.CompanyId, retainedDocumentId, cancellationToken) is not null)
        {
            documentId = retainedDocumentId;
            sourceReference = FinanceMailboxPdfEvidence.SourceReference(pdf.AttachmentSnapshotId);
        }
        if (pdf.DocumentId is Guid existingDocumentId)
        {
            if (existingDocumentId != documentId)
                throw new InvalidOperationException("source_pdf_already_linked");
            var linkedDocument = await ReadMailboxPdfDocumentAsync(command.CompanyId, documentId, cancellationToken);
            EnsureMailboxPdfDocument(linkedDocument, sourceReference, hash);
            if (!FinanceMailboxPdfEvidence.IsScanCleared(linkedDocument!.IngestionStatus))
                throw new InvalidOperationException("source_pdf_scan_required");
            return new(command.InboxItemId, billId, documentId, hash);
        }

        if (!string.Equals(review.ReviewHash, command.ExpectedReviewHash, StringComparison.Ordinal))
            throw new InvalidOperationException("supplier_bill_review_changed");
        if (_sourceDocumentStorage is null || _sourceDocumentIngestion is null)
            throw new InvalidOperationException("source_pdf_storage_unavailable");

        var document = await ReadMailboxPdfDocumentAsync(command.CompanyId, documentId, cancellationToken);
        if (document is null)
        {
            var bytes = await FetchExactMailboxPdfAsync(command, hash, cancellationToken);
            var fileName = $"{pdf.AttachmentSnapshotId:N}.pdf";
            var storageKey = $"companies/{command.CompanyId:N}/documents/{documentId:N}/{fileName}";
            await using var stream = new MemoryStream(bytes, writable: false);
            var stored = await _sourceDocumentStorage.WriteAsync(new(command.CompanyId, documentId, storageKey, fileName, PdfMediaType, stream),
                cancellationToken);
            var staged = new CompanyKnowledgeDocument(documentId, command.CompanyId, review.BillReference,
                CompanyKnowledgeDocumentType.Reference, stored.StorageKey, stored.StorageUrl, fileName, PdfMediaType, ".pdf", bytes.Length,
                new()
                {
                    [SupplierBillIntakeAgentTools.SourceDocumentChecksumKey] = JsonValue.Create(hash),
                    ["financeBillId"] = JsonValue.Create(billId.ToString("D")),
                    ["mailboxAttachmentSnapshotId"] = JsonValue.Create(pdf.AttachmentSnapshotId.ToString("D"))
                }, new(command.CompanyId, CompanyKnowledgeDocumentAccessScope.CompanyVisibility), sourceReference);
            _dbContext.CompanyKnowledgeDocuments.Add(staged);
            try
            {
                await _dbContext.SaveChangesAsync(cancellationToken);
                document = staged;
            }
            catch (DbUpdateException)
            {
                _dbContext.Entry(staged).State = EntityState.Detached;
                document = await ReadMailboxPdfDocumentAsync(command.CompanyId, documentId, cancellationToken);
                if (document is null)
                    throw;
            }
        }
        EnsureMailboxPdfDocument(document, sourceReference, hash);
        if (document.IngestionStatus == CompanyKnowledgeDocumentIngestionStatus.Blocked)
            throw new InvalidOperationException("source_pdf_scan_required");
        if (!FinanceMailboxPdfEvidence.IsScanCleared(document.IngestionStatus))
        {
            await _sourceDocumentIngestion.ProcessAsync(command.CompanyId, documentId, requireProductionScanner: true, cancellationToken);
            document = await ReadMailboxPdfDocumentAsync(command.CompanyId, documentId, cancellationToken);
            if (document is null || !FinanceMailboxPdfEvidence.IsScanCleared(document.IngestionStatus))
                throw new InvalidOperationException("source_pdf_scan_required");
        }

        var strategy = _dbContext.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var current = await ReadAgentReviewAsync(new(command.CompanyId, command.InboxItemId), cancellationToken);
            if (current?.OperationalBillId != billId || current.SourcePdf?.AttachmentSnapshotId != command.AttachmentSnapshotId ||
                !string.Equals(current.SourcePdf.Sha256, hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("supplier_bill_review_changed");
            var bill = await _dbContext.FinanceBills.IgnoreQueryFilters().SingleAsync(item =>
                item.CompanyId == command.CompanyId && item.Id == billId && item.SourceDetectedBillId == command.InboxItemId, cancellationToken);
            var receipt = new SupplierBillMailboxPdfLinkReceipt(command.InboxItemId, billId, documentId, hash);
            if (bill.DocumentId == documentId)
                return receipt;
            if (!string.Equals(current.ReviewHash, command.ExpectedReviewHash, StringComparison.Ordinal))
                throw new InvalidOperationException("supplier_bill_review_changed");

            var approvedDocument = await ReadMailboxPdfDocumentAsync(command.CompanyId, documentId, cancellationToken);
            EnsureMailboxPdfDocument(approvedDocument, sourceReference, hash);
            if (!FinanceMailboxPdfEvidence.IsScanCleared(approvedDocument!.IngestionStatus))
                throw new InvalidOperationException("source_pdf_scan_required");
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            bill.LinkMailboxSourceDocument(documentId, now);
            approvedDocument.SetMetadataValue(SupplierBillIntakeAgentTools.OriginatingProviderApproval,
                JsonValue.Create(command.OriginatingApprovalId.ToString("D")));
            await _auditEventWriter.WriteAsync(new(command.CompanyId, AuditActorTypes.User, command.ActorUserId,
                "finance.supplier_bill.source_pdf_linked", AuditTargetTypes.CompanyDocument, documentId.ToString("N"),
                AuditEventOutcomes.Succeeded, "Verified the exact supplier bill mailbox PDF and linked the scanned source document.",
                ["finance_bill", "finance_mailbox_attachment"], new Dictionary<string, string?>
                {
                    ["billId"] = billId.ToString("D"), ["inboxItemId"] = command.InboxItemId.ToString("D"),
                    ["attachmentSnapshotId"] = command.AttachmentSnapshotId.ToString("D"),
                    ["sourceChecksum"] = hash, ["approvalId"] = command.OriginatingApprovalId.ToString("D")
                }, OccurredUtc: now), cancellationToken);
            await _dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return receipt;
        });
    }

    private async Task<byte[]> FetchExactMailboxPdfAsync(
        LinkSupplierBillMailboxPdfCommand command, string expectedHash, CancellationToken cancellationToken)
    {
        if (_mailboxProviderRegistry is null || _mailboxReadLease is null)
            throw new InvalidOperationException("source_pdf_mailbox_unavailable");
        var detected = await _dbContext.DetectedBills.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(item => item.CompanyId == command.CompanyId && item.Id == command.InboxItemId, cancellationToken);
        var source = await ReadExactAgentSourceAsync(detected, cancellationToken);
        if (source?.Attachment is not { SourceType: BillSourceType.PdfAttachment } attachment ||
            attachment.Id != command.AttachmentSnapshotId ||
            !string.Equals(attachment.ContentHash, expectedHash, StringComparison.OrdinalIgnoreCase) ||
            attachment.SizeBytes is > MaximumMailboxPdfBytes)
            throw new InvalidOperationException("source_pdf_checksum_required");
        var connection = await _dbContext.MailboxConnections.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == command.CompanyId && item.Id == source.Snapshot.MailboxConnectionId &&
                item.Purpose == MailboxPurpose.Finance && item.Status == MailboxConnectionStatus.Active, cancellationToken);
        if (connection is null || !connection.CapabilityFlags.HasFlag(MailboxCapability.ReadMessages))
            throw new InvalidOperationException("source_pdf_mailbox_unavailable");
        try
        {
            var provider = _mailboxProviderRegistry.Resolve(connection.Provider);
            var lease = await _mailboxReadLease.AcquireReadAsync(command.CompanyId, connection.Id, provider.ReadRequiredScopes, cancellationToken);
            var file = await provider.GetAttachmentContentAsync(lease.AccessToken, new(source.Snapshot.ExternalMessageId,
                attachment.ExternalAttachmentId, attachment.FileName, PdfMediaType), cancellationToken);
            if (file is null || !string.Equals(attachment.ExternalAttachmentId, file.ExternalAttachmentId, StringComparison.Ordinal) ||
                file.Content.Length > MaximumMailboxPdfBytes || !file.Content.AsSpan().StartsWith("%PDF-"u8))
                throw new InvalidOperationException("source_pdf_bytes_unavailable");
            if (!string.Equals(expectedHash, Convert.ToHexString(SHA256.HashData(file.Content)), StringComparison.Ordinal))
                throw new InvalidOperationException("source_pdf_checksum_changed");
            return file.Content;
        }
        catch (Exception exception) when (exception is HttpRequestException or KeyNotFoundException)
        {
            throw new InvalidOperationException("source_pdf_bytes_unavailable", exception);
        }
    }

    private Task<CompanyKnowledgeDocument?> ReadMailboxPdfDocumentAsync(Guid companyId, Guid documentId, CancellationToken cancellationToken) =>
        _dbContext.CompanyKnowledgeDocuments.IgnoreQueryFilters()
            .SingleOrDefaultAsync(item => item.CompanyId == companyId && item.Id == documentId, cancellationToken);

    private static void EnsureMailboxPdfDocument(CompanyKnowledgeDocument? document, string sourceReference, string expectedHash)
    {
        if (document?.SourceRef != sourceReference ||
            !string.Equals(document.Metadata.GetValueOrDefault(SupplierBillIntakeAgentTools.SourceDocumentChecksumKey)?.ToString(),
                expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("source_pdf_checksum_changed");
    }

    private async Task<Guid?> FindRetainedMailboxPdfAsync(DetectedBill bill, CancellationToken cancellationToken)
    {
        var source = await ReadExactAgentSourceAsync(bill, cancellationToken);
        if (source?.Attachment is not { SourceType: BillSourceType.PdfAttachment } attachment || !IsSha256(attachment.ContentHash))
            return null;

        var documentId = FinanceMailboxPdfEvidence.DocumentId(bill.CompanyId, attachment.Id);
        var document = await ReadMailboxPdfDocumentAsync(bill.CompanyId, documentId, cancellationToken);
        return document is not null && FinanceMailboxPdfEvidence.Matches(document, attachment) &&
            FinanceMailboxPdfEvidence.IsScanCleared(document.IngestionStatus) ? documentId : null;
    }

    private static bool IsSha256(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
