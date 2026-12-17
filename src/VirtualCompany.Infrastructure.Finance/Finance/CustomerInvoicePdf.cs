using System.Globalization;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Finance;

internal static class CustomerInvoicePdf
{
    public static string OriginalEvidenceMessage => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
    {
        "sv" => "Testkopian är bifogad. Koppla fakturans original-PDF före bokföring.",
        "fr" => "La copie de test est jointe. Associez le PDF original de la facture avant la comptabilisation.",
        "es" => "Se ha adjuntado la copia de prueba. Vincula el PDF original antes de contabilizar.",
        _ => "The test copy is attached. Link the original invoice PDF before posting."
    };

    public static bool IsTestCopy(IReadOnlyDictionary<string, JsonNode?> metadata) =>
        metadata.TryGetValue(CustomerInvoiceSourceDocumentEvidence.TestCopyMetadataKey, out var value) &&
        value is JsonValue json && json.TryGetValue<bool>(out var testCopy) && testCopy;

    public static string? AccountingChecksum(CompanyKnowledgeDocument? document) =>
        document is not null && !IsTestCopy(document.Metadata) &&
        document.Metadata.TryGetValue("checksum_sha256", out var value)
            ? value?.ToString()
            : null;

    public static async Task<byte[]> ReadAsync(Stream source, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > CustomerInvoiceSourceDocumentEvidence.MaximumPdfBytes)
                throw new CustomerInvoiceSourceDocumentException("customer_invoice_pdf_too_large");
            buffer.Write(chunk, 0, read);
        }

        var bytes = buffer.ToArray();
        if (!bytes.AsSpan().StartsWith("%PDF-"u8) ||
            bytes.AsSpan(Math.Max(0, bytes.Length - 1024)).LastIndexOf("%%EOF"u8) < 0)
            throw new CustomerInvoiceSourceDocumentException("customer_invoice_pdf_invalid");
        return bytes;
    }
}
