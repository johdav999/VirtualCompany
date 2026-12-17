using System.Text;
using VirtualCompany.Infrastructure.Finance;

namespace VirtualCompany.Finance.Tests;

public sealed class SpanishBillingDocumentTests
{
    [Fact]
    public void SpanishInvoice_RendersDeterministicallyInTheRecipientsLocale()
    {
        const string snapshot = """
            {
                "documentNumber": "VC-25",
                "draft": {"issueDate":"2026-07-01","dueDate":"2026-07-31","currency":"SEK","netTotal":100.50,"taxTotal":20.10,"grossTotal":120.60},
                "seller": {"legalName":"Exempel AB"},
                "buyer": {"legalName":"Cliente de prueba"},
                "lines": [{"description":"Consultoría","quantity":1,"netAmount":100.50,"taxAmount":20.10,"grossAmount":120.60}]
            }
            """;

        var pdf = DeterministicInvoicePdf.Render(snapshot, "es-ES", "v1");
        var text = Encoding.Latin1.GetString(pdf);

        Assert.Contains("/Lang (es-ES)", text);
        Assert.Contains("FACTURA VC-25", text);
        Assert.Contains("Fecha de vencimiento: 31/7/2026", text.Replace("/07/", "/7/"));
        Assert.Contains("IVA: 20,10", text);
        Assert.Contains("Total: 120,60 SEK", text);
        Assert.Contains("Página 1 de 1", text);
        Assert.Equal(pdf, DeterministicInvoicePdf.Render(snapshot, "es-ES", "v1"));
        Assert.Equal("Factura VC-25", BillingDocumentText.Format("es-ES", "InvoiceSubject", "VC-25"));
        Assert.Contains("saldo pendiente de 120,60 SEK", BillingDocumentText.ReminderBody("es-ES",
            "VC-25", new DateOnly(2026, 7, 31), 120.60m, "SEK"));
    }
}

