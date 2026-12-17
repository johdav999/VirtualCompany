namespace VirtualCompany.Shared.Contracts.Finance;

public sealed record XeroInvoiceExportRequest(Guid ContactId, string RevenueAccountCode, string ExpectedResultHash);
public sealed record XeroInvoiceExportStatus(Guid WriteRequestId, Guid? ApprovalId, string Status, string? ExternalId, string? FailureCategory);
