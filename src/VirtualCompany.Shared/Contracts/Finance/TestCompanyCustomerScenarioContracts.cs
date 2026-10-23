using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Shared.Contracts.Finance;

public sealed record TestCompanyCustomerReceiptInput(decimal Amount, string Currency, string Reference);
public sealed record RunTestCompanyCustomerScenarioRequest(string IdempotencyKey, long Generation,
    string Scenario, Guid InvoiceId, DateOnly BusinessDate, Guid? BindingId,
    IReadOnlyList<TestCompanyCustomerReceiptInput> Receipts);
public sealed record TestCompanyCustomerScenarioChoiceDto(TestCompanyDefinitionIdentity Identity, bool Available, string ReasonCode);
public sealed record TestCompanyCustomerScenarioInvoiceDto(Guid Id, string Number, string Currency,
    DateOnly DueDate, decimal RemainingBalance, string Path);
public sealed record TestCompanyCustomerScenarioSetupDto(DateOnly BusinessDate,
    IReadOnlyList<TestCompanyCustomerScenarioChoiceDto> Scenarios,
    IReadOnlyList<TestCompanyCustomerScenarioInvoiceDto> Invoices, SimulatedBankSetupDto Bank,
    bool CollectionPolicyReady, string Mode = "simulated");
public sealed record TestCompanyCustomerScenarioRecordDto(string Type, Guid Id, string? Path);
public sealed record TestCompanyCustomerScenarioStepDto(string Key, string Status, string? Decision,
    string? Explanation, IReadOnlyList<TestCompanyCustomerScenarioRecordDto> Records);
public sealed record TestCompanyCustomerScenarioRunDto(Guid Id, Guid CompanyId, long Generation,
    RunTestCompanyCustomerScenarioRequest Parameters, string Status, decimal RemainingBalance,
    string SettlementStatus, IReadOnlyList<TestCompanyCustomerScenarioStepDto> Steps, string Mode = "simulated");
