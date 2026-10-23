using System.Globalization;
using VirtualCompany.Application.Companies;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class TestCompanySupplierInvoiceRenderer : ITestCompanySupplierInvoiceRenderer
{
    public byte[] Render(TestCompanySupplierInvoice i)
    {
        string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
        var lines = new List<string>
        {
            $"SUPPLIER {(i.OriginalInvoiceNumber is null ? "INVOICE" : "CREDIT NOTE")} {i.Number}", "FICTIONAL TEST COMPANY INPUT - DO NOT PAY", "",
            $"Supplier: {i.SupplierName}", $"Bill to: {i.BuyerName}",
            $"Invoice number: {i.Number}",
            $"Invoice date: {i.InvoiceDate:yyyy-MM-dd}", $"Due date: {i.DueDate:yyyy-MM-dd}",
            $"Payment terms: {i.DueDate.DayNumber - i.InvoiceDate.DayNumber} days", "",
            "Description                    Quantity    Unit price    Net",
            $"Fictional consulting services | {i.Quantity:0} | {Money(i.UnitPrice)} | {Money(i.Net)}",
            "", $"Net amount: {Money(i.Net)} {i.Currency}",
            $"Scenario VAT (25%): {Money(i.Tax)} {i.Currency}",
            $"TOTAL DUE: {Money(i.Total)} {i.Currency}", "",
            $"Payment reference: {i.Number}", "No payment account. Review only; no transfer is authorised."
        };
        if (i.OriginalInvoiceNumber is not null) lines.Insert(6, $"Original invoice: {i.OriginalInvoiceNumber}");
        if (i.IncludePurchaseReference) lines.Insert(6, $"Purchase reference: {i.PurchaseReference ?? "MISSING"}");
        if (i.IsDuplicateCopy) lines.Add("Duplicate copy of the same supplier invoice - do not pay twice.");
        return DeterministicInvoicePdf.Build(lines, i.Number, "en-GB");
    }
}
