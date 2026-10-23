namespace VirtualCompany.Shared.Contracts.Companies;

public sealed record SendTestCompanySupplierBillsRequest(string IdempotencyKey, Guid SenderConnectionId,
    Guid ReceivingConnectionId, string SupplierName, int Count, int Seed, DateOnly InvoiceDate,
    DateOnly DueDate, string Currency, string? SenderAddress = null, string? ReceivingAddress = null, string? BuyerName = null);
public sealed record TestCompanySupplierMailboxDto(Guid Id, string Address, string Purpose, bool CanSend, bool CanReceive);
public sealed record TestCompanySupplierBillSetupDto(IReadOnlyList<TestCompanySupplierMailboxDto> Mailboxes, string Explanation, string Currency);
public sealed record TestCompanySupplierBillRunDto(Guid Id, Guid CompanyId, SendTestCompanySupplierBillsRequest Parameters,
    string Status, DateTime CreatedUtc, DateTime? CompletedUtc, IReadOnlyList<TestCompanySupplierBillStepDto> Steps);
public sealed record TestCompanySupplierBillStepDto(string Key, string Status, int Attempts, string? MessageId,
    string? ProviderReference, string? WaitingCondition, string? FailureMessage, IReadOnlyList<TestCompanyRunRecordDto> Records);
