namespace VirtualCompany.Shared.Contracts.Finance;

public sealed record TestCompanyAccountingCapabilityDto(string Provider, string Mode, bool Available,
    string ReasonCode, string Explanation, IReadOnlyList<string> AllowedOperations);
public sealed record TestCompanyAccountingBindingDto(Guid CompanyId, string Provider, Guid ConnectionId,
    string OrganisationId, string Environment, long Generation, long Revision, bool Revoked,
    bool Ready, string ReasonCode, DateTime VerifiedUtc);
public sealed record TestCompanyAccountingSetupDto(IReadOnlyList<TestCompanyAccountingCapabilityDto> Providers,
    TestCompanyAccountingBindingDto? Binding);
public sealed record BindTestCompanyAccountingRequest(string Provider, Guid ConnectionId, long ExpectedRevision);
public sealed record RevokeTestCompanyAccountingRequest(long ExpectedRevision);
public sealed record QueueTestCompanyAccountingExportRequest(Guid LedgerEntryId, long ExpectedBindingRevision);
public sealed record TestCompanyAccountingOperationDto(Guid ExportId, Guid WriteRequestId, Guid? ApprovalId,
    string Status, string? ProviderReference, string? Summary, long BindingRevision, long Generation);
