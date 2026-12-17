namespace VirtualCompany.Shared.Contracts.Chat;

public sealed record SharedAgentChatOverdueInvoices(
    DateOnly AsOfDate,
    int InvoiceCount,
    string? SingleCustomer,
    IReadOnlyList<SharedAgentChatInvoiceTotal> Totals,
    IReadOnlyList<SharedAgentChatInvoiceRow> Invoices);

public sealed record SharedAgentChatInvoiceTotal(string Currency, decimal Amount);

public sealed record SharedAgentChatInvoiceRow(
    Guid InvoiceId, string Reference, string Customer, DateOnly DueDate, int DaysOverdue, decimal Outstanding, string Currency);
