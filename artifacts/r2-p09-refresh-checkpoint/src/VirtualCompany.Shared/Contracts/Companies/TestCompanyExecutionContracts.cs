namespace VirtualCompany.Shared.Contracts.Companies;

public sealed record TestCompanyDefinitionIdentity(string Key, int Version, string DefinitionHash);
public sealed record TestCompanyExecutionEnvelope(Guid CompanyId, long Generation, Guid ActorUserId,
    string BusinessKey, Guid? OccurrenceId = null, Guid? RunId = null);
public sealed record TestCompanyExecutionLimits(int MaximumOccurrences, int MaximumRecordsPerOccurrence,
    DateTime StartsUtc, DateTime EndsUtc);
public sealed record TestCompanyCapabilityDto(string Key, int Version, bool Available, string ReasonCode);
public sealed record TestCompanyProviderBindingDecision(bool Allowed, string Mode, string Provider,
    Guid? ConnectionId, string? OrganisationId, string? BindingFingerprint, string ReasonCode);
public sealed record TestCompanyExecutionAttemptDto(Guid Id, long Generation, string BusinessKey,
    string Kind, string State, DateTime ExpiresUtc, string? ReasonCode);
public sealed record TestCompanyExecutionDiagnosticsDto(Guid CompanyId, long Generation, string Lifecycle,
    bool RestorationBlocked, IReadOnlyList<TestCompanyExecutionAttemptDto> BlockingAttempts,
    IReadOnlyList<TestCompanyCapabilityDto> Capabilities);
public sealed record TestCompanyResetParticipantPreview(string Participant, bool Supported,
    string Fingerprint, IReadOnlyList<string> ManagedRecords, IReadOnlyList<string> PreservedRecords,
    IReadOnlyList<string> Blockers);
