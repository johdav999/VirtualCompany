using System.Data;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Workflows;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Observability;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class SupplierBillSourceDocumentService(
    VirtualCompanyDbContext db,
    ICompanyContextAccessor companyContext,
    ICompanyDocumentService documents,
    ICompanyDocumentStorage storage,
    IDistributedLockProvider locks,
    ICorrelationContextAccessor correlation,
    TimeProvider clock) : ISupplierBillSourceDocumentService
{
    private const string BillUploadKey = "supplier_bill_source_upload";
    private const string PdfType = "application/pdf";
    private const string ChecksumKey = SupplierBillIntakeAgentTools.SourceDocumentChecksumKey;

    public async Task<IReadOnlyList<SupplierBillSourceDocumentChoice>> ListAsync(
        Guid companyId, Guid billId, CancellationToken cancellationToken)
    {
        await LoadBillAsync(companyId, billId, cancellationToken);
        var available = await documents.ListAsync(companyId, cancellationToken);
        return available.Where(IsEligible)
            .Select(document => new SupplierBillSourceDocumentChoice(document.Id, document.Title, document.OriginalFileName))
            .ToArray();
    }

    public async Task LinkAsync(Guid companyId, Guid billId, Guid documentId, Guid actorUserId, CancellationToken cancellationToken)
    {
        await using var lease = await AcquireAsync(companyId, billId, cancellationToken);
        var bill = await LoadBillAsync(companyId, billId, cancellationToken);
        if (bill.DocumentId == documentId)
            return;

        await EnsureCanAddAsync(bill, cancellationToken);
        var choice = await documents.GetAsync(companyId, documentId, cancellationToken)
            ?? throw new SupplierBillSourceDocumentException("bill_source_document_not_found");
        await SaveLinkAsync(bill, choice, actorUserId, "company_documents", cancellationToken);
    }

    public async Task UploadAsync(Guid companyId, Guid billId, string fileName, Stream stream,
        Guid actorUserId, CancellationToken cancellationToken)
    {
        await using var lease = await AcquireAsync(companyId, billId, cancellationToken);
        var bill = await LoadBillAsync(companyId, billId, cancellationToken);
        var bytes = await ReadPdfAsync(stream, cancellationToken);
        var checksum = Convert.ToHexString(SHA256.HashData(bytes));
        if (bill.DocumentId is Guid linkedId)
        {
            var linked = await documents.GetAsync(companyId, linkedId, cancellationToken);
            if (linked is not null && MatchesUpload(linked.Metadata, billId, checksum))
                return;
        }

        await EnsureCanAddAsync(bill, cancellationToken);
        var name = Path.GetFileName(fileName.Replace('\\', '/'));
        if (!string.Equals(Path.GetExtension(name), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new SupplierBillSourceDocumentException("bill_source_invalid_pdf");
        var uploads = await db.CompanyKnowledgeDocuments.AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.OriginalFileName == name)
            .ToListAsync(cancellationToken);
        var matching = uploads.FirstOrDefault(item => MatchesUpload(item.Metadata, billId, checksum));
        var document = matching is null ? null : await documents.GetAsync(companyId, matching.Id, cancellationToken);
        if (document is null)
        {
            using var content = new MemoryStream(bytes, writable: false);
            document = await documents.UploadAsync(companyId, new(
                Path.GetFileNameWithoutExtension(name), "reference",
                new() { ["visibility"] = "company", ["roles"] = new JsonArray(FinanceAccess.ViewRoles
                    .Order(StringComparer.Ordinal).Select(role => (JsonNode?)JsonValue.Create(role)).ToArray()) },
                new() { [BillUploadKey] = billId.ToString("D") },
                name, PdfType, bytes.Length, content), cancellationToken);
        }

        await SaveLinkAsync(bill, document, actorUserId, "upload", cancellationToken);
    }

    private async Task SaveLinkAsync(FinanceBill original, CompanyKnowledgeDocumentDto document, Guid actorUserId,
        string origin, CancellationToken cancellationToken)
    {
        if (!IsEligible(document))
            throw new SupplierBillSourceDocumentException("bill_source_not_ready");

        try
        {
            await using var content = await storage.OpenReadAsync(document.StorageKey, cancellationToken);
            var bytes = await ReadPdfAsync(content, cancellationToken);
            if (!string.Equals(Checksum(document.Metadata), Convert.ToHexString(SHA256.HashData(bytes)), StringComparison.OrdinalIgnoreCase))
                throw new SupplierBillSourceDocumentException("bill_source_document_unavailable");
        }
        catch (IOException)
        {
            throw new SupplierBillSourceDocumentException("bill_source_document_unavailable");
        }

        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var bill = await LoadBillAsync(original.CompanyId, original.Id, cancellationToken);
            if (bill.DocumentId == document.Id)
                return;
            await EnsureCanAddAsync(bill, cancellationToken);

            var now = clock.GetUtcNow().UtcDateTime;
            bill.LinkSourceDocument(document.Id, now);
            var audit = new FinanceIntegrationAuditEvent(Guid.NewGuid(), bill.CompanyId, null, "manual",
                "supplier_bill_source_document", FinanceIntegrationAuditOutcomes.Succeeded, "bill", bill.Id, null,
                correlation.CorrelationId, "Linked a source document to the supplier bill.", now);
            audit.Metadata["document_id"] = document.Id.ToString("D");
            audit.Metadata["actor_user_id"] = actorUserId.ToString("D");
            audit.Metadata["origin"] = origin;
            audit.Metadata["checksum_sha256"] = Checksum(document.Metadata);
            db.Attach(bill).Property(item => item.DocumentId).IsModified = true;
            db.Entry(bill).Property(item => item.UpdatedUtc).IsModified = true;
            db.FinanceIntegrationAuditEvents.Add(audit);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            finally
            {
                db.Entry(bill).State = EntityState.Detached;
                db.Entry(audit).State = EntityState.Detached;
            }
        });
    }

    private async Task EnsureCanAddAsync(FinanceBill bill, CancellationToken cancellationToken)
    {
        if (bill.DocumentId.HasValue)
            throw new SupplierBillSourceDocumentException("bill_source_already_linked");
        if (await db.SupplierBillAccountingProfiles.AsNoTracking().AnyAsync(profile =>
                profile.CompanyId == bill.CompanyId && profile.BillId == bill.Id &&
                (profile.Status == SupplierBillAccountingStatuses.Posted ||
                 profile.Status == SupplierBillAccountingStatuses.Reversed ||
                 profile.Status == SupplierBillAccountingStatuses.AwaitingApproval ||
                 profile.Status == SupplierBillAccountingStatuses.ReadyToPost), cancellationToken))
            throw new SupplierBillSourceDocumentException("bill_source_accounting_locked");
    }

    private async Task<FinanceBill> LoadBillAsync(Guid companyId, Guid billId, CancellationToken cancellationToken)
    {
        EnsureTenant(companyId);
        return await db.FinanceBills.AsNoTracking().SingleOrDefaultAsync(
            item => item.CompanyId == companyId && item.Id == billId, cancellationToken)
            ?? throw new SupplierBillSourceDocumentException("bill_source_bill_not_found");
    }

    private async Task<IDistributedLockHandle> AcquireAsync(Guid companyId, Guid billId, CancellationToken cancellationToken)
    {
        EnsureTenant(companyId);
        return await locks.TryAcquireAsync($"supplier-bill-source:{companyId:N}:{billId:N}", TimeSpan.FromMinutes(3), cancellationToken)
            ?? throw new SupplierBillSourceDocumentException("bill_source_busy");
    }

    private void EnsureTenant(Guid companyId)
    {
        if (companyContext.CompanyId != companyId)
            throw new UnauthorizedAccessException();
    }

    private static bool IsEligible(CompanyKnowledgeDocumentDto document) =>
        document.ContentType == PdfType && document.FileSizeBytes is > 0 and <= SupplierBillSourceDocumentRules.MaximumPdfBytes &&
        !CustomerInvoicePdf.IsTestCopy(document.Metadata) &&
        Checksum(document.Metadata) is { Length: 64 } hash && hash.All(Uri.IsHexDigit) &&
        document.IngestionStatus is CompanyKnowledgeDocumentIngestionStatusValues.ScanClean or
            CompanyKnowledgeDocumentIngestionStatusValues.Processing or CompanyKnowledgeDocumentIngestionStatusValues.Processed;

    private static bool MatchesUpload(IReadOnlyDictionary<string, JsonNode?> metadata, Guid billId, string checksum) =>
        metadata.GetValueOrDefault(BillUploadKey)?.ToString() == billId.ToString("D") &&
        string.Equals(Checksum(metadata), checksum, StringComparison.OrdinalIgnoreCase);

    private static string? Checksum(IReadOnlyDictionary<string, JsonNode?> metadata) =>
        metadata.GetValueOrDefault(ChecksumKey)?.ToString();

    private static async Task<byte[]> ReadPdfAsync(Stream stream, CancellationToken cancellationToken)
    {
        try
        {
            return await CustomerInvoicePdf.ReadAsync(stream, cancellationToken);
        }
        catch (CustomerInvoiceSourceDocumentException ex)
        {
            throw new SupplierBillSourceDocumentException(ex.Code == "customer_invoice_pdf_too_large"
                ? "bill_source_too_large"
                : "bill_source_invalid_pdf");
        }
    }
}
