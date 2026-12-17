using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Infrastructure.Finance;

internal sealed record XeroInvoiceReview(Guid DraftId, long DraftVersion, string SourceHash, Guid TenantId,
    string CustomerName, decimal Net, decimal Tax, decimal Total, XeroSalesDraft Invoice)
{
    internal static Guid WriteId(Guid companyId, Guid draftId) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"xero.invoice_export:{companyId:N}:{draftId:N}")).AsSpan(0, 16));

    internal static string Hash(string json) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();

    internal static XeroInvoiceReview Create(CustomerInvoiceDraft draft, Guid tenantId, XeroInvoiceExportRequest input, string? invoiceNumber)
    {
        if (string.IsNullOrWhiteSpace(input.ExpectedResultHash) || input.ExpectedResultHash != draft.ResultHash)
            throw new InvalidOperationException("xero_export_review_changed");
        if (input.ContactId == Guid.Empty || string.IsNullOrWhiteSpace(input.RevenueAccountCode) ||
            input.RevenueAccountCode.Length > 10 || input.RevenueAccountCode.Any(char.IsControl))
            throw new ArgumentException("xero_export_invalid_mapping");
        if (draft.Currency != "GBP" || draft.DocumentType != CustomerInvoiceDraftDocumentTypes.Invoice ||
            draft.Status is not (CustomerInvoiceDraftStatusValues.Issued or CustomerInvoiceDraftStatusValues.Draft) ||
            draft.PolicyPackKey != UnitedKingdomDomesticVatPolicyPack.PackKey ||
            draft.BlockersJson != "[]" || draft.GrossTotal <= 0 || draft.RoundingAmount != 0 || draft.Lines.Count == 0 ||
            draft.Customer.CompanyId != draft.CompanyId || draft.Lines.Any(line => line.CompanyId != draft.CompanyId ||
                line.TaxRuleKey != UnitedKingdomDomesticVatPolicyPack.SalesRule || line.TaxRate != .20m ||
                decimal.Round(line.UnitPrice, 4) != line.UnitPrice || decimal.Round(line.Quantity, 4) != line.Quantity ||
                decimal.Round(line.Quantity * line.UnitPrice * (1 - line.DiscountPercent / 100), 2, MidpointRounding.AwayFromZero) != line.NetAmount))
            throw new InvalidOperationException("xero_export_source_unsupported");

        var lines = draft.Lines.OrderBy(x => x.Sequence).Select(x => new XeroSalesLine(x.Description, x.Quantity,
            x.UnitPrice, x.DiscountPercent, input.RevenueAccountCode.Trim(), "OUTPUT2", x.TaxAmount)).ToArray();
        return new(draft.Id, draft.Version, draft.ResultHash, tenantId, draft.Customer.Name, draft.NetTotal, draft.TaxTotal,
            draft.GrossTotal, new("ACCREC", "DRAFT", "GBP", "Exclusive", draft.IssueDate, draft.DueDate,
                invoiceNumber, $"VC-{draft.Id:N}", new(input.ContactId), lines));
    }

    internal Guid? Match(JsonElement response)
    {
        if (!response.TryGetProperty("Invoices", out var items) || items.ValueKind != JsonValueKind.Array || items.GetArrayLength() != 1)
            return null;
        var item = items[0];
        if (item.GetProperty("Type").GetString() != "ACCREC" || item.GetProperty("Status").GetString() != "DRAFT" ||
            item.GetProperty("CurrencyCode").GetString() != "GBP" || item.GetProperty("Reference").GetString() != Invoice.Reference ||
            item.GetProperty("Contact").GetProperty("ContactID").GetGuid() != Invoice.Contact.ContactID ||
            item.GetProperty("SubTotal").GetDecimal() != Net || item.GetProperty("TotalTax").GetDecimal() != Tax ||
            item.GetProperty("Total").GetDecimal() != Total ||
            (Invoice.InvoiceNumber != null && item.GetProperty("InvoiceNumber").GetString() != Invoice.InvoiceNumber) ||
            !DateMatches(item, "DateString", Invoice.Date) || !DateMatches(item, "DueDateString", Invoice.DueDate) ||
            (item.TryGetProperty("HasErrors", out var errors) && errors.GetBoolean()))
            return null;
        var lines = item.GetProperty("LineItems");
        if (lines.GetArrayLength() != Invoice.LineItems.Length) return null;
        for (var i = 0; i < Invoice.LineItems.Length; i++)
        {
            var a = Invoice.LineItems[i];
            var b = lines[i];
            if (b.GetProperty("Description").GetString() != a.Description || b.GetProperty("AccountCode").GetString() != a.AccountCode ||
                b.GetProperty("TaxType").GetString() != a.TaxType || b.GetProperty("Quantity").GetDecimal() != a.Quantity ||
                b.GetProperty("UnitAmount").GetDecimal() != a.UnitAmount || b.GetProperty("TaxAmount").GetDecimal() != a.TaxAmount ||
                (b.TryGetProperty("DiscountRate", out var rate) ? rate.GetDecimal() : 0m) != a.DiscountRate) return null;
        }
        var id = item.GetProperty("InvoiceID").GetGuid();
        return id == Guid.Empty ? null : id;
    }

    private static bool DateMatches(JsonElement item, string field, DateOnly expected) =>
        item.TryGetProperty(field, out var value) && value.GetString() is { Length: >= 10 } date &&
        date[..10] == expected.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}

internal sealed record XeroSalesDraft(string Type, string Status, string CurrencyCode, string LineAmountTypes,
    DateOnly Date, DateOnly DueDate, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InvoiceNumber,
    string Reference, XeroInvoiceContact Contact, XeroSalesLine[] LineItems);
internal sealed record XeroInvoiceContact(Guid ContactID);
internal sealed record XeroSalesLine(string Description, decimal Quantity, decimal UnitAmount, decimal DiscountRate,
    string AccountCode, string TaxType, decimal TaxAmount);

