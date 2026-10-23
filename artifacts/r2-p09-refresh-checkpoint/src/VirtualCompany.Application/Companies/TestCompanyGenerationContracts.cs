using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Application.Companies;

public interface ITestCompanyExecutionBoundary
{
    Task ExecuteAsync(TestCompanyExecutionEnvelope envelope, string kind, Func<CancellationToken, Task> action, CancellationToken ct);
    Task<T> ExecuteAsync<T>(TestCompanyExecutionEnvelope envelope, string kind, Func<CancellationToken, Task<T>> action, CancellationToken ct);
    Task CheckAsync(Guid companyId, long generation, CancellationToken ct);
    // Called only by an owning adapter after positively finding the retained provider operation.
    Task ConfirmSubmissionAsync(Guid companyId, long generation, string businessKey, string providerReference, CancellationToken ct);
    Task FenceAsync(Guid companyId, long generation, Guid actorUserId, CancellationToken ct);
    Task<TestCompanyExecutionDiagnosticsDto> GetAsync(Guid companyId, CancellationToken ct);
}

public interface ITestCompanyResetParticipant
{
    string Key { get; }
    Task<TestCompanyResetParticipantPreview> PreviewAsync(TestCompanyExecutionEnvelope envelope, CancellationToken ct);
    Task QuiesceAsync(TestCompanyExecutionEnvelope envelope, Guid resetId, CancellationToken ct);
    Task RestoreAsync(TestCompanyExecutionEnvelope envelope, Guid resetId, string stage, CancellationToken ct);
    Task RecoverAsync(TestCompanyExecutionEnvelope envelope, Guid resetId, string stage, CancellationToken ct);
}

public interface ITestCompanyScenarioExecutor<TParameters, TResult>
{
    TestCompanyDefinitionIdentity Identity { get; }
    Task<TResult> ExecuteAsync(TestCompanyExecutionEnvelope envelope, TParameters parameters, CancellationToken ct);
}

public interface ITestCompanyScenarioDescriptor
{
    TestCompanyCapabilityDto Capability { get; }
}

public sealed record TestCompanyProviderBindingRequest(Guid CompanyId, long Generation, string Provider,
    Guid ConnectionId, string Mode, string? OrganisationId, string? BindingFingerprint);

public interface ITestCompanyProviderBindingVerifier
{
    string Provider { get; }
    Task<TestCompanyProviderBindingDecision> VerifyAsync(TestCompanyProviderBindingRequest request, CancellationToken ct);
}

public interface ITestCompanyProviderBindingPolicy
{
    Task<TestCompanyProviderBindingDecision> EvaluateAsync(TestCompanyProviderBindingRequest request, CancellationToken ct);
}

// Flows through nested scopes, including the existing outbox dispatchers. Never infer a
// queued job's generation from the current company: absent legacy metadata means zero.
public static class TestCompanyExecutionContext
{
    private static readonly AsyncLocal<TestCompanyExecutionEnvelope?> CurrentValue = new();
    private static readonly AsyncLocal<(Guid Id, Guid Owner)?> LeaseValue = new();
    public static TestCompanyExecutionEnvelope? Current => CurrentValue.Value;
    public static (Guid Id, Guid Owner)? Lease => LeaseValue.Value;
    public static IDisposable Enter(TestCompanyExecutionEnvelope envelope, (Guid Id, Guid Owner)? lease = null)
    {
        var previous = CurrentValue.Value;
        var previousLease = LeaseValue.Value;
        CurrentValue.Value = envelope;
        LeaseValue.Value = lease;
        return new Restore(previous, previousLease);
    }
    private sealed class Restore(TestCompanyExecutionEnvelope? previous, (Guid Id, Guid Owner)? previousLease) : IDisposable
    {
        public void Dispose() { CurrentValue.Value = previous; LeaseValue.Value = previousLease; }
    }
    public static string Key(long generation, string legacyKey) => generation == 0 ? legacyKey : $"generation:{generation}:{legacyKey}";
}
