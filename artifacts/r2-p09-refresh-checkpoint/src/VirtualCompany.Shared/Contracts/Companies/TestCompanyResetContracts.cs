namespace VirtualCompany.Shared.Contracts.Companies;

public sealed record TestCompanyResetPreviewDto(Guid? PreviewId, Guid CompanyId, int Version, long SourceGeneration,
    string Fingerprint, Guid? BaselineRunId, string? TemplateVersion, string? DefinitionHash,
    bool Supported, IReadOnlyList<TestCompanyResetParticipantPreview> Participants,
    IReadOnlyList<string> Blockers, string FreshAlternative, DateTime? ExpiresUtc);
public sealed record ConfirmTestCompanyResetRequest(Guid PreviewId, string Fingerprint, bool ConfirmDestructive);
public sealed record TestCompanyResetProgressDto(Guid Id, Guid CompanyId, Guid ActorUserId, long SourceGeneration,
    long TargetGeneration, string State, int CompletedStages, string? FailureCode, string? FailureMessage,
    Guid BaselineRunId, string TemplateVersion, string Fingerprint, DateTime CreatedUtc, DateTime? CompletedUtc);
