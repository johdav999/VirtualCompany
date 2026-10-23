namespace VirtualCompany.Shared.Contracts.Companies;

public sealed record PopulateTestCompanyRequest(string IdempotencyKey, int Seed, string Size,
    DateOnly StartDate, DateOnly EndDate, string TemplateVersion = "fictional-services/1", bool AdditionalPopulation = false);

public sealed record TestCompanyRunRecordDto(string RecordType, Guid RecordId, string Purpose)
{
    public bool Available { get; init; } = true;
    public Guid? RetiredByResetId { get; init; }
}
public sealed record TestCompanyRunStepDto(string Key, int Order, string Status, int Attempts,
    DateTime? StartedUtc, DateTime? CompletedUtc, string? FailureCode, string? FailureMessage,
    string? WaitingCondition, IReadOnlyList<TestCompanyRunRecordDto> Records);
public sealed record TestCompanyRunDto(Guid Id, Guid CompanyId, string Kind, string TemplateVersion, string Currency,
    PopulateTestCompanyRequest Parameters, Guid ActorUserId, string CorrelationId, string Status,
    DateTime CreatedUtc, DateTime? CompletedUtc, IReadOnlyList<string> SetupRequirements,
    IReadOnlyList<TestCompanyRunStepDto> Steps)
{
    public string? DefinitionHash { get; init; }
    public long ExecutionGeneration { get; init; }
}

public static class TestCompanyPopulationReasonCodes
{
    public const string Invalid = "test_company_population_invalid";
    public const string Conflict = "test_company_population_conflict";
    public const string Baseline = "test_company_population_baseline_incompatible";
}
