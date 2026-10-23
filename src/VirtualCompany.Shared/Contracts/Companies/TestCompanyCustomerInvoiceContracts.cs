namespace VirtualCompany.Shared.Contracts.Companies;

public sealed record GenerateTestCompanyCustomerInvoicesRequest(string IdempotencyKey, Guid CustomerId,
    int Count, int Seed, DateOnly IssueDate, DateOnly DueDate, string Description, decimal Quantity,
    decimal UnitPrice, string TaxRuleKey, string TaxClassification, string StopAt,
    string? RecipientEmail = null, Guid? SenderConnectionId = null, Guid? SeriesId = null,
    Guid? FiscalPeriodId = null, string? VoucherSeriesCode = null, string? TaxEvidence = null);
public sealed record TestCompanyInvoiceChoiceDto(Guid Id, string Name);
public sealed record TestCompanyCustomerInvoiceSetupDto(string Currency,
    IReadOnlyList<TestCompanyInvoiceChoiceDto> Customers, IReadOnlyList<TestCompanyInvoiceChoiceDto> Senders,
    IReadOnlyList<TestCompanyInvoiceChoiceDto> Series, IReadOnlyList<TestCompanyInvoiceChoiceDto> Periods,
    IReadOnlyList<string> VoucherSeries, IReadOnlyList<string> TaxRules, IReadOnlyList<string> ApprovedRecipients);
public sealed record TestCompanyCustomerInvoiceRunDto(Guid Id, Guid CompanyId,
    GenerateTestCompanyCustomerInvoicesRequest Parameters, string Status, DateTime CreatedUtc,
    IReadOnlyList<TestCompanyCustomerInvoiceStepDto> Steps);
public sealed record TestCompanyCustomerInvoiceStepDto(string Key, string Status, string? WaitingCondition,
    string? Explanation, IReadOnlyList<TestCompanyRunRecordDto> Records, string? ProviderReference = null);
