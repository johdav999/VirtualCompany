using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Application.Companies;

public interface ITestCompanyPopulationService
{
    Task<TestCompanyRunDto> PopulateAsync(Guid companyId, PopulateTestCompanyRequest request, CancellationToken ct);
    Task<IReadOnlyList<TestCompanyRunDto>> ListAsync(Guid companyId, CancellationToken ct);
    Task<TestCompanyRunDto?> GetAsync(Guid companyId, Guid runId, CancellationToken ct);
    Task<TestCompanyRunDto> ResumeAsync(Guid companyId, Guid runId, CancellationToken ct);
}
public sealed record TestCompanyPopulationRequestedMessage(Guid CompanyId, Guid RunId, string StepKey) { public long ExecutionGeneration { get; init; } }
public interface ITestCompanyPopulationDispatcher
{
    Task ProcessAsync(TestCompanyPopulationRequestedMessage message, CancellationToken ct);
}
public interface ITestCompanyFixtureService
{
    Task<IReadOnlyList<string>> GetSetupRequirementsAsync(Guid companyId, CancellationToken ct);
    Task ValidateBaselineAsync(Guid companyId, CancellationToken ct);
    Task ValidateAdditionalAsync(Guid companyId, PopulateTestCompanyRequest parameters, string currency, CancellationToken ct);
    Task<IReadOnlyList<TestCompanyRunRecordDto>> ApplyAsync(Guid companyId, Guid actorId,
        PopulateTestCompanyRequest parameters, string currency, string stepKey, CancellationToken ct);
}

// Version 1 is immutable. New definitions must receive a new version and executor.
public static class TestCompanyPopulationTemplateV1
{
    public const string Version = "fictional-services/1";
    public static (int Customers, int Suppliers, int Products, int History) Counts(string size) => size switch
    {
        "small" => (2, 2, 3, 5), "medium" => (5, 3, 5, 20), "large" => (10, 5, 8, 50),
        _ => throw new TestCompanyException(TestCompanyPopulationReasonCodes.Invalid, "Size must be small, medium, or large.")
    };
    public static PopulateTestCompanyRequest Normalize(PopulateTestCompanyRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Trim().Length > 128 ||
            request.TemplateVersion != Version || request.StartDate.Year < 2000 || request.EndDate.Year > 2100 ||
            request.EndDate < request.StartDate || request.EndDate.DayNumber - request.StartDate.DayNumber > 365)
            throw new TestCompanyException(TestCompanyPopulationReasonCodes.Invalid,
                "Use template fictional-services/1, a key of 1–128 characters, and ordered dates within 2000–2100 spanning at most 366 days.");
        var normalized = request with { IdempotencyKey = request.IdempotencyKey.Trim().ToLowerInvariant(), Size = request.Size?.Trim().ToLowerInvariant() ?? "" };
        _ = Counts(normalized.Size);
        return normalized;
    }
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static Guid Id(Guid companyId, string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes($"{companyId:N}:{Version}:{key}")).AsSpan(0, 16));
    public static decimal Price(int seed, string key) => 100m +
        Convert.ToUInt32(Hash(seed.ToString(CultureInfo.InvariantCulture) + ":" + key)[..8], 16) % 1900;
    public static string DatasetKey(PopulateTestCompanyRequest p) => FormattableString.Invariant($"{p.Seed}:{p.Size}:{p.StartDate:yyyy-MM-dd}:{p.EndDate:yyyy-MM-dd}");
}
