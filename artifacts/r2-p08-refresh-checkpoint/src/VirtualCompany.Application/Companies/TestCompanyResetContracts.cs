using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Application.Companies;

public interface ITestCompanyResetService
{
    Task<TestCompanyResetPreviewDto> PreviewAsync(Guid companyId, CancellationToken ct);
    Task<TestCompanyResetPreviewDto> SavePreviewAsync(Guid companyId, CancellationToken ct);
    Task<TestCompanyResetProgressDto> ConfirmAsync(Guid companyId, ConfirmTestCompanyResetRequest request, CancellationToken ct);
    Task<TestCompanyResetProgressDto> GetAsync(Guid companyId, Guid resetId, CancellationToken ct);
    Task<IReadOnlyList<TestCompanyResetProgressDto>> ListAsync(Guid companyId, CancellationToken ct);
    Task<TestCompanyResetProgressDto> RecoverAsync(Guid companyId, Guid resetId, CancellationToken ct);
}

// Coverage is explicit. New company-owned dependencies fail closed until their owner
// supplies reset support. This extends participant discovery without changing P01 DTOs.
public interface ITestCompanyResetScopeContributor
{
    IReadOnlyCollection<Type> CoveredEntityTypes { get; }
}

public static class TestCompanyResetContext
{
    private static readonly AsyncLocal<Guid?> Value = new();
    public static Guid? Current => Value.Value;
    public static IDisposable Enter(Guid id)
    {
        var prior = Value.Value; Value.Value = id; return new Restore(prior);
    }
    private sealed class Restore(Guid? prior) : IDisposable { public void Dispose() => Value.Value = prior; }
}
