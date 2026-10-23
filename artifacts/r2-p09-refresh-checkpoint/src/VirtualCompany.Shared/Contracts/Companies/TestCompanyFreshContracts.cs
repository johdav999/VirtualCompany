namespace VirtualCompany.Shared.Contracts.Companies;
public sealed record CreateFreshTestCompanyRequest(string IdempotencyKey, string Name, string TemplateVersion,
    int Seed, string Size, DateOnly StartDate, DateOnly EndDate, bool ConfirmNewCompany);
public sealed record FreshTestCompanyOperationDto(Guid Id, Guid SourceCompanyId, CreateFreshTestCompanyRequest Parameters,
    string Status, DateTime CreatedUtc, Guid? NewCompanyId, string? NewCompanyName,
    TestCompanyRunDto? Population, string? Explanation)
{
    public string? DefinitionHash { get; init; }
    public long ExecutionGeneration { get; init; }
}
