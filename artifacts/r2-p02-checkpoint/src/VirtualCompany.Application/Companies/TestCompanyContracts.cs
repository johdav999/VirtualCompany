using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Application.Companies;

public interface ITestCompanyService
{
    Task<CreateTestCompanyResult> CreateAsync(CreateTestCompanyRequest request, CancellationToken cancellationToken);
    Task<TestCompanyProfileDto?> GetProfileAsync(Guid companyId, CancellationToken cancellationToken);
}

// Internal provisioning boundary. The ordinary HTTP onboarding command cannot set test identity.
public interface ITestCompanyOnboardingService
{
    Task<CreateCompanyResultDto> CreateAsync(CreateCompanyCommand command, Guid companyId, CancellationToken cancellationToken);
}

public sealed class TestCompanyOptions
{
    public const string SectionName = "TestCompanies";
    public bool CreationEnabled { get; set; }
}

public sealed class TestCompanyException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
