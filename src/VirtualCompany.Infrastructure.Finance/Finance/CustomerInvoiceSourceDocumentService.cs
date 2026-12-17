using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Workflows;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class CustomerInvoiceSourceDocumentService(
    VirtualCompanyDbContext db,
    ICompanyContextAccessor companyContext,
    ICompanyDocumentService documents,
    ICompanyDocumentStorage storage,
    IDistributedLockProvider locks,
    CustomerInvoiceProviderPdf providerPdf,
    ITestCompanyExternalActionGuard testCompanies,
    TimeProvider clock) : ICustomerInvoiceSourceDocumentService
{
    private const string InvoiceMetadata = "source_customer_invoice_id";
    private const string ProviderMetadata = "source_customer_invoice_provider";

    public async Task<Stream?> OpenAsync(Guid companyId, Guid invoiceId, CancellationToken cancellationToken)
    {
        if (companyContext.CompanyId != companyId)
            throw new UnauthorizedAccessException();

        var documentId = await db.FinanceInvoices.AsNoTracking()
            .Where(invoice => invoice.CompanyId == companyId && invoice.Id == invoiceId)
            .Select(invoice => invoice.DocumentId)
            .SingleOrDefaultAsync(cancellationToken);
        if (documentId is not Guid id)
            return null;

        var document = await documents.GetAsync(companyId, id, cancellationToken);
        if (document?.ContentType != "application/pdf" || document.IngestionStatus is not
            (CompanyKnowledgeDocumentIngestionStatusValues.ScanClean or
             CompanyKnowledgeDocumentIngestionStatusValues.Processing or
             CompanyKnowledgeDocumentIngestionStatusValues.Processed))
            return null;

        return await storage.OpenReadAsync(document.StorageKey, cancellationToken);
    }

    public async Task ImportAsync(Guid companyId, Guid invoiceId, Guid actorUserId, CancellationToken cancellationToken)
    {
        await using var lease = await LockAsync(companyId, invoiceId, cancellationToken);
        var invoice = await LoadAsync(companyId, invoiceId, cancellationToken);
        if (HasOriginal(invoice))
            return;

        await TestCompanyExecutionProtection.EnsureUnsupportedAllowedAsync(testCompanies, companyId, cancellationToken);
        var source = db.Entry(invoice);
        var sourceProvider = (string?)source.Property("ProviderKey").CurrentValue;
        var sourceReference = (Guid?)source.Property("FinanceExternalReferenceId").CurrentValue;
        var reference = await db.FinanceExternalReferences.AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.InternalRecordId == invoiceId && item.EntityType == "invoice" &&
                (sourceProvider == null || item.ProviderKey == sourceProvider) &&
                (sourceReference == null || item.Id == sourceReference))
            .OrderByDescending(item => item.UpdatedUtc)
            .FirstOrDefaultAsync(cancellationToken);
        if (reference is null)
            throw new CustomerInvoiceSourceDocumentException("customer_invoice_pdf_no_reference");
        FinanceRecordSourcePolicy.EnsureProviderCanAct(source, reference.ProviderKey);

        byte[] pdf;
        using var providerTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        providerTimeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            pdf = await providerPdf.FetchAsync(reference, actorUserId, providerTimeout.Token);
        }
        catch (FortnoxApiException ex) when (ex.RequiresReconnect || ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new CustomerInvoiceSourceDocumentException("customer_invoice_pdf_provider_access");
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new CustomerInvoiceSourceDocumentException("customer_invoice_pdf_provider_access");
        }
        catch (XeroConnectionException ex) when (ex.RequiresReconnect)
        {
            throw new CustomerInvoiceSourceDocumentException("customer_invoice_pdf_provider_access");
        }
        catch (Exception ex) when (ex is FortnoxApiException or HttpRequestException or XeroConnectionException or JsonException ||
            ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new CustomerInvoiceSourceDocumentException("customer_invoice_pdf_provider_failed");
        }

        await StoreAsync(invoice, actorUserId, pdf, testCopy: false, reference, cancellationToken);
    }

    public async Task AttachAsync(Guid companyId, Guid invoiceId, Guid actorUserId, Stream content, bool testCopy, CancellationToken cancellationToken)
    {
        await using var lease = await LockAsync(companyId, invoiceId, cancellationToken);
        var invoice = await LoadAsync(companyId, invoiceId, cancellationToken);
        if (HasOriginal(invoice) || (testCopy && invoice.DocumentId is not null))
            return;

        var pdf = await CustomerInvoicePdf.ReadAsync(content, cancellationToken);
        await StoreAsync(invoice, actorUserId, pdf, testCopy, null, cancellationToken);
    }

    private async Task<IDistributedLockHandle> LockAsync(Guid companyId, Guid invoiceId, CancellationToken cancellationToken)
    {
        if (companyContext.CompanyId != companyId)
            throw new UnauthorizedAccessException();

        return await locks.TryAcquireAsync($"customer-invoice-source:{companyId:N}:{invoiceId:N}",
            TimeSpan.FromMinutes(3), cancellationToken)
            ?? throw new CustomerInvoiceSourceDocumentException("customer_invoice_pdf_busy");
    }

    private async Task<FinanceInvoice> LoadAsync(Guid companyId, Guid invoiceId, CancellationToken cancellationToken) =>
        await db.FinanceInvoices.Include(invoice => invoice.Document)
            .SingleOrDefaultAsync(invoice => invoice.CompanyId == companyId && invoice.Id == invoiceId, cancellationToken)
            ?? throw new CustomerInvoiceSourceDocumentException("customer_invoice_pdf_invoice_not_found");

    private static bool HasOriginal(FinanceInvoice invoice) =>
        invoice.DocumentId is not null && (invoice.Document is null || !CustomerInvoicePdf.IsTestCopy(invoice.Document.Metadata));

    private async Task StoreAsync(FinanceInvoice invoice, Guid actorUserId, byte[] pdf, bool testCopy,
        FinanceExternalReference? reference, CancellationToken cancellationToken)
    {
        var checksum = Convert.ToHexString(SHA256.HashData(pdf)).ToLowerInvariant();
        if (!testCopy && invoice.Document is { } previous && CustomerInvoicePdf.IsTestCopy(previous.Metadata) &&
            Metadata(previous, "checksum_sha256")?.Equals(checksum, StringComparison.OrdinalIgnoreCase) == true)
            throw new CustomerInvoiceSourceDocumentException("customer_invoice_pdf_is_test_copy");

        var origin = testCopy ? "test-copy" : reference?.ProviderKey ?? "uploaded";
        var fileName = $"invoice-{invoice.Id:N}-{origin}.pdf";
        var candidates = await db.CompanyKnowledgeDocuments
            .Where(document => document.CompanyId == invoice.CompanyId && document.OriginalFileName == fileName)
            .ToListAsync(cancellationToken);
        // Reuse a completed upload if a previous request lost its connection before recording the link.
        var document = candidates.FirstOrDefault(candidate =>
            Metadata(candidate, InvoiceMetadata) == invoice.Id.ToString("D") &&
            Metadata(candidate, ProviderMetadata) == origin &&
            Metadata(candidate, "checksum_sha256")?.Equals(checksum, StringComparison.OrdinalIgnoreCase) == true &&
            CustomerInvoicePdf.IsTestCopy(candidate.Metadata) == testCopy);
        if (document is null)
        {
            using var content = new MemoryStream(pdf, writable: false);
            var uploaded = await documents.UploadAsync(invoice.CompanyId, new(
                testCopy ? $"TEST COPY · Invoice {invoice.InvoiceNumber}" : $"Invoice {invoice.InvoiceNumber} · PDF",
                "reference",
                new() { ["visibility"] = "company", ["roles"] = new JsonArray(FinanceAccess.ViewRoles
                    .Order(StringComparer.Ordinal).Select(role => (JsonNode?)JsonValue.Create(role)).ToArray()) },
                new()
                {
                    [InvoiceMetadata] = invoice.Id.ToString("D"),
                    [ProviderMetadata] = origin,
                    ["provider_invoice_id"] = reference?.ExternalId,
                    [CustomerInvoiceSourceDocumentEvidence.TestCopyMetadataKey] = testCopy
                },
                fileName, "application/pdf", pdf.Length, content), cancellationToken);
            document = await db.CompanyKnowledgeDocuments.SingleAsync(item =>
                item.CompanyId == invoice.CompanyId && item.Id == uploaded.Id, cancellationToken);
        }

        invoice.LinkSourceDocument(document);
        var audit = new FinanceIntegrationAuditEvent(Guid.NewGuid(), invoice.CompanyId, reference?.ConnectionId,
            reference?.ProviderKey ?? "manual", "customer_invoice_source_document", FinanceIntegrationAuditOutcomes.Succeeded,
            "invoice", invoice.Id, reference?.ExternalId, document.Id.ToString("N"),
            testCopy ? "Linked a test copy to the customer invoice." : "Linked a source PDF to the customer invoice.",
            clock.GetUtcNow().UtcDateTime);
        audit.Metadata["document_id"] = document.Id.ToString("D");
        audit.Metadata["actor_user_id"] = actorUserId.ToString("D");
        audit.Metadata["test_copy"] = testCopy;
        db.FinanceIntegrationAuditEvents.Add(audit);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static string? Metadata(CompanyKnowledgeDocument document, string key) =>
        document.Metadata.TryGetValue(key, out var value) ? value?.ToString() : null;
}
