using System.Text;
using VirtualCompany.Infrastructure.Finance;

namespace VirtualCompany.Finance.Tests;

public sealed class FrenchInvoiceDocumentTests
{
    [Fact]
    public void Invoice_renders_French_labels_dates_and_amounts_deterministically()
    {
        const string snapshot = """
            {
                "documentNumber": "INV-42",
                "draft": {"issueDate":"2026-07-01","dueDate":"2026-07-31","currency":"SEK","netTotal":100.50,"taxTotal":20.10,"grossTotal":120.60},
                "seller": {"legalName":"Exemple AB"},
                "buyer": {"legalName":"Société cliente"},
                "lines": [{"description":"Prestation","quantity":1,"netAmount":100.50,"taxAmount":20.10,"grossAmount":120.60}]
            }
            """;

        var pdf = DeterministicInvoicePdf.Render(snapshot, "fr-FR", "v1");
        var content = Encoding.Latin1.GetString(pdf);

        Assert.Contains("/Lang (fr-FR)", content);
        Assert.Contains("FACTURE INV-42", content);
        Assert.Contains("Échéance: 31/07/2026", content);
        Assert.Contains("TVA: 20,10", content);
        Assert.Contains("120,60 SEK", content);
        Assert.Contains("Page 1 sur 1", content);
        Assert.Equal(pdf, DeterministicInvoicePdf.Render(snapshot, "fr-FR", "v1"));
    }
}
