using System.Globalization;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class CompanyFinanceReadService
{
    private async Task<FinanceAgentQueryResultDto> ResolveInvoiceStatusAsync(
        GetFinanceAgentQueryQuery query, string sourceFilter, CancellationToken cancellationToken)
    {
        var culture = CultureInfo.CurrentUICulture;
        var swedish = culture.TwoLetterISOLanguageName == "sv";
        string Text(string en, string sv) => swedish ? sv : en;

        var observedAt = DateTime.UtcNow;
        var reference = query.InvoiceNumber?.Trim();
        if (reference is not { Length: > 0 and <= 64 } ||
            query.InvoiceKind is not (null or "customer" or "supplier"))
        {
            return Result(Text("Which invoice should I check? Enter its exact reference.",
                "Vilken faktura ska jag kontrollera? Ange den exakta fakturareferensen."));
        }

        var number = reference.ToUpperInvariant();
        var bills = query.InvoiceKind == "customer" ? [] : await ApplySourceFilter(
                _dbContext.FinanceBills.IgnoreQueryFilters().AsNoTracking()
                    .Where(bill => bill.CompanyId == query.CompanyId && bill.BillNumber.ToUpper() == number),
                query.CompanyId, sourceFilter, "supplier_invoice", "bill")
            .Select(bill => new InvoiceStatusRow(bill.Id, "bill", bill.CounterpartyId, bill.Counterparty.Name,
                bill.BillNumber, bill.DueUtc, bill.Amount, bill.Currency, bill.Status, bill.PostingStatus, bill.SettlementStatus))
            .Take(2).ToArrayAsync(cancellationToken);
        var invoices = query.InvoiceKind == "supplier" || bills.Length > 1 ? [] : await ApplySourceFilter(
                _dbContext.FinanceInvoices.IgnoreQueryFilters().AsNoTracking()
                    .Where(invoice => invoice.CompanyId == query.CompanyId && invoice.InvoiceNumber.ToUpper() == number),
                query.CompanyId, sourceFilter, "invoice")
            .Select(invoice => new InvoiceStatusRow(invoice.Id, "invoice", invoice.CounterpartyId, invoice.Counterparty.Name,
                invoice.InvoiceNumber, invoice.DueUtc, invoice.Amount, invoice.Currency, null, invoice.PostingStatus, invoice.SettlementStatus))
            .Take(2).ToArrayAsync(cancellationToken);

        if (bills.Length + invoices.Length > 1)
        {
            return Result(Text($"More than one invoice matches {reference}. Is this a customer invoice or a supplier bill? Include the customer or supplier name if you know it.",
                $"Flera fakturor matchar {reference}. Är det en kundfaktura eller en leverantörsfaktura? Ange gärna kundens eller leverantörens namn."));
        }

        var row = bills.SingleOrDefault() ?? invoices.SingleOrDefault();
        if (row is null)
        {
            return Result(Text($"I couldn’t find an invoice with reference {reference} in this company.",
                $"Jag kunde inte hitta en faktura med referensen {reference} i det här företaget."));
        }

        var recordLabel = row.RecordType == "bill" ? Text("Supplier bill", "Leverantörsfaktura") : Text("Customer invoice", "Kundfaktura");
        var amount = $"{row.Currency} {row.Amount.ToString("N2", culture)}";
        var identity = string.IsNullOrWhiteSpace(row.CounterpartyName)
            ? $"{recordLabel} {row.Reference}, {amount}."
            : $"{recordLabel} {row.Reference} · {row.CounterpartyName} · {amount}.";
        var posting = FinanceDocumentPostingStatuses.Normalize(row.PostingStatus) switch
        {
            FinanceDocumentPostingStatuses.Draft => Text("Unposted", "Ej bokförd"),
            FinanceDocumentPostingStatuses.Booked => Text("Posted", "Bokförd"),
            FinanceDocumentPostingStatuses.Cancelled => Text("Cancelled", "Makulerad"),
            _ => Text("Unknown", "Okänd")
        };
        var payment = FinanceSettlementStatuses.Normalize(row.SettlementStatus) switch
        {
            FinanceSettlementStatuses.Paid => Text("Paid", "Betald"),
            FinanceSettlementStatuses.Unpaid => Text("Unpaid", "Obetald"),
            FinanceSettlementStatuses.PartiallyPaid => Text("Partially paid", "Delbetald"),
            FinanceSettlementStatuses.Credited => Text("Credited", "Krediterad"),
            _ => Text("Unknown", "Okänd")
        };
        var approval = row.BillStatus?.Trim().ToLowerInvariant() switch
        {
            "approved" => Text("Bill review approved. ", "Fakturagranskningen är godkänd. "),
            "pending_approval" => Text("Bill review awaiting approval. ", "Fakturagranskningen väntar på godkännande. "),
            "rejected" => Text("Bill review rejected. ", "Fakturagranskningen har avslagits. "),
            _ => string.Empty
        };
        var recordedStatus = Text($"{approval}Accounting: {posting}. Payment: {payment}.",
            $"{approval}Bokföring: {posting}. Betalning: {payment}.");
        var item = new FinanceAgentQueryItemDto(row.Id, row.RecordType, row.CounterpartyId,
            row.CounterpartyName, row.Reference, row.DueUtc, row.Amount, row.Currency, recordedStatus,
            1, null, null, [row.Id], []);
        return Result($"{identity}\n\n{recordedStatus}", item);

        FinanceAgentQueryResultDto Result(string summary, FinanceAgentQueryItemDto? item = null) =>
            new(query.CompanyId, FinanceAgentQueryIntents.GetInvoiceStatus, FinanceAgentQueryIntents.GetInvoiceStatus,
                summary, item?.Currency ?? string.Empty, observedAt, new(observedAt, null, observedAt, null, null, "UTC"),
                item is null ? [] : [item], [], item?.SourceRecordIds ?? [], sourceFilter);
    }

    private sealed record InvoiceStatusRow(Guid Id, string RecordType, Guid CounterpartyId, string CounterpartyName,
        string Reference, DateTime DueUtc, decimal Amount, string Currency, string? BillStatus, string PostingStatus,
        string SettlementStatus);
}
