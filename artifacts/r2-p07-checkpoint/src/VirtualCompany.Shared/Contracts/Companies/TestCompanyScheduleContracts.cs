using System.Text.Json.Serialization;

namespace VirtualCompany.Shared.Contracts.Companies;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(TestCompanySupplierScheduleInput), "supplier_bill")]
[JsonDerivedType(typeof(TestCompanyCustomerScheduleInput), "customer_invoice")]
[JsonDerivedType(typeof(TestCompanyCustomerReceiptScheduleInput), "customer_receipt")]
public abstract record TestCompanyScheduleInput;
public sealed record TestCompanySupplierScheduleInput(SendTestCompanySupplierBillsRequest Parameters) : TestCompanyScheduleInput;
public sealed record TestCompanyCustomerScheduleInput(GenerateTestCompanyCustomerInvoicesRequest Parameters) : TestCompanyScheduleInput;
public sealed record TestCompanyCustomerReceiptScheduleInput(VirtualCompany.Shared.Contracts.Finance.RunTestCompanyCustomerScenarioRequest Parameters) : TestCompanyScheduleInput;

public sealed record TestCompanyScheduleSettings(TestCompanyDefinitionIdentity Scenario,
    TestCompanyScheduleInput Input, DateOnly FirstDate, TimeOnly LocalTime, int EveryDays,
    TestCompanyExecutionLimits Limits, int MaximumRecordsPerDay);
public sealed record CreateTestCompanyScheduleRequest(string IdempotencyKey, TestCompanyScheduleSettings Settings);
public sealed record UpdateTestCompanyScheduleRequest(long ExpectedVersion, TestCompanyScheduleSettings Settings);
public sealed record TestCompanyScheduleCommand(long ExpectedVersion);
public sealed record PauseTestCompanyScheduleRequest(long ExpectedVersion, bool CancelReservedOccurrences);
public sealed record TestCompanyScheduleCapabilityDto(TestCompanyDefinitionIdentity Scenario, bool Available, string ReasonCode);
public sealed record TestCompanyScheduleRunDto(Guid Id, string Kind, string Status, IReadOnlyList<TestCompanyRunRecordDto> Records);
public sealed record TestCompanyScheduleOccurrenceDto(Guid Id, DateTime DueUtc, DateOnly LocalDate, string State,
    int RecordCount, int Attempts, Guid? RunId, string? RunPath, string? RunStatus, string? ReasonCode, DateTime? ClaimExpiresUtc);
public sealed record TestCompanyScheduleDto(Guid Id, Guid CompanyId, long Generation, long Version,
    string State, string Timezone, TestCompanyDefinitionIdentity Template, TestCompanyScheduleSettings Settings,
    DateTime? NextDueUtc, int ReservedOccurrences, string? ReasonCode, Guid? QuiescedByResetId,
    IReadOnlyList<TestCompanyScheduleOccurrenceDto> Occurrences);
