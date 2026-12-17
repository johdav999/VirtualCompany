using System.Security.Cryptography;
using System.Text;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Application.Mailbox;

public static class FinanceMailboxPdfEvidence
{
    public static string SourceReference(Guid attachmentId) => $"finance-mailbox-attachment:{attachmentId:N}";

    public static Guid DocumentId(Guid companyId, Guid attachmentId) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{companyId:N}/{SourceReference(attachmentId)}")).AsSpan(0, 16));

    public static bool Matches(CompanyKnowledgeDocument document, EmailAttachmentSnapshot attachment) =>
        document.CompanyId == attachment.CompanyId &&
        document.SourceRef == SourceReference(attachment.Id) &&
        document.ContentType == "application/pdf" &&
        string.Equals(document.Metadata.GetValueOrDefault(SupplierBillIntakeAgentTools.SourceDocumentChecksumKey)?.ToString(),
            attachment.ContentHash, StringComparison.OrdinalIgnoreCase);

    public static bool IsScanCleared(CompanyKnowledgeDocumentIngestionStatus status) => status is
        CompanyKnowledgeDocumentIngestionStatus.ScanClean or CompanyKnowledgeDocumentIngestionStatus.Processing or
        CompanyKnowledgeDocumentIngestionStatus.Processed;
}
