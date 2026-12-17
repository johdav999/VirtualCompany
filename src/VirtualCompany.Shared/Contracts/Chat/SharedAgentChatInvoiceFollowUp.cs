namespace VirtualCompany.Shared.Contracts.Chat;

public sealed record SharedAgentChatInvoiceFollowUp(
    DateOnly ObservedDate,
    int UnavailableCount,
    IReadOnlyList<SharedAgentChatInvoiceFollowUpRow> Invoices);

public sealed record SharedAgentChatInvoiceFollowUpRow(
    Guid InvoiceId,
    string Reference,
    string Customer,
    DateOnly DueDate,
    decimal Outstanding,
    string Currency,
    string SettlementStatus,
    string NextStep);
