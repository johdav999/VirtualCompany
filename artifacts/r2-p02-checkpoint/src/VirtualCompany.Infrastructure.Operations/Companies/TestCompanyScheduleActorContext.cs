using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

// Internal, scoped only around a scheduler invocation already admitted by P01. Never populated from HTTP fields.
internal static class TestCompanyScheduleActorContext
{
    private static readonly AsyncLocal<TestCompanyExecutionEnvelope?> Value = new();
    public static TestCompanyExecutionEnvelope? Current => Value.Value;
    public static IDisposable Enter(TestCompanyExecutionEnvelope envelope)
    { var previous = Value.Value; Value.Value = envelope; return new Restore(previous); }
    private sealed class Restore(TestCompanyExecutionEnvelope? previous) : IDisposable
    { public void Dispose() => Value.Value = previous; }
}
