using System.Globalization;
using System.Text.Json;
using VirtualCompany.Domain.Enums;
using static VirtualCompany.Infrastructure.Finance.SpirisFinanceIntegrationMapper;

namespace VirtualCompany.Infrastructure.Finance;

internal sealed record SpirisDocumentSnapshot(DateTime Issued, DateTime Due, decimal Amount, string Currency, decimal Settled,
    string Status, string Settlement, string Posting, string DueStatus, string Kind)
{
    public static SpirisDocumentSnapshot Read(JsonElement row, bool purchase, DateTime today)
    {
        var currency = RequiredText(row, "CurrencyCode", 3).ToUpperInvariant();
        if (currency.Length != 3 || !currency.All(char.IsAsciiLetter)) throw Invalid("invalid_CurrencyCode");
        var issued = AccountingDate(row, "InvoiceDate");
        var due = AccountingDate(row, "DueDate");
        if (!row.TryGetProperty("IsCreditInvoice", out var flag) || flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw Invalid("invalid_IsCreditInvoice");
        var credit = flag.GetBoolean();
        var amount = Money(row, purchase ? "TotalAmount" : "TotalAmountInvoiceCurrency");
        var remaining = Money(row, "RemainingAmountInvoiceCurrency");
        if ((!credit && (amount < 0 || remaining < 0)) || Math.Abs(remaining) > Math.Abs(amount)) throw Invalid("invalid_invoice_balance");
        amount = credit ? -Math.Abs(amount) : amount;
        remaining = Math.Abs(remaining);
        var settled = Math.Abs(amount) - remaining;
        var offset = row.TryGetProperty("SetOffAmountInvoiceCurrency", out var value) && value.ValueKind == JsonValueKind.Number
            ? Math.Abs(Money(row, "SetOffAmountInvoiceCurrency")) : 0m;
        var settlement = remaining == 0 ? (offset > 0 && offset == Math.Abs(amount) ? FinanceSettlementStatuses.Credited : FinanceSettlementStatuses.Paid)
            : settled == 0 ? FinanceSettlementStatuses.Unpaid : FinanceSettlementStatuses.PartiallyPaid;
        var posting = FinanceDocumentPostingStatuses.Booked;
        if (purchase)
        {
            if (!row.TryGetProperty("Status", out var status) || status.ValueKind != JsonValueKind.Number || !status.TryGetInt32(out var code)) throw Invalid("missing_Status");
            posting = code switch { 0 => FinanceDocumentPostingStatuses.Draft, 1 => FinanceDocumentPostingStatuses.Booked,
                2 => FinanceDocumentPostingStatuses.Cancelled, _ => throw Invalid("unknown_Status") };
        }
        var statusKey = posting switch { FinanceDocumentPostingStatuses.Cancelled => "void", FinanceDocumentPostingStatuses.Draft => "draft",
            _ => remaining == 0 ? settlement : "open" };
        var dueStatus = credit || remaining == 0 || posting != FinanceDocumentPostingStatuses.Booked ? FinanceDocumentDueStatuses.NotDue
            : due < today ? FinanceDocumentDueStatuses.Overdue : due <= today.AddDays(7) ? FinanceDocumentDueStatuses.DueSoon : FinanceDocumentDueStatuses.NotDue;
        var kind = purchase ? (credit ? FinanceDocumentKinds.SupplierCreditNote : FinanceDocumentKinds.SupplierInvoice)
            : (credit ? FinanceDocumentKinds.CreditNote : FinanceDocumentKinds.Invoice);
        return new(issued, due, amount, currency, settled, statusKey, settlement, posting, dueStatus, kind);
    }

    private static DateTime AccountingDate(JsonElement row, string key)
    {
        var text = RequiredText(row, key, 64);
        // An invoice date is a civil business date. Converting local midnight to UTC can change its accounting period.
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
            throw Invalid("invalid_" + key);
        return DateTime.SpecifyKind(date.Date, DateTimeKind.Utc);
    }

    private static decimal Money(JsonElement row, string key)
    {
        if (!row.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var amount)
            || amount <= -10000000000000000m || amount >= 10000000000000000m || decimal.Round(amount, 2) != amount) throw Invalid("invalid_" + key);
        return amount;
    }
}
