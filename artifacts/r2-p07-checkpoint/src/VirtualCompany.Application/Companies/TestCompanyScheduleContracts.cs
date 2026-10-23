using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Application.Companies;

public interface ITestCompanyScheduleService
{
    Task<IReadOnlyList<TestCompanyScheduleCapabilityDto>> CapabilitiesAsync(Guid companyId, CancellationToken ct);
    Task<IReadOnlyList<TestCompanyScheduleDto>> ListAsync(Guid companyId, CancellationToken ct);
    Task<TestCompanyScheduleDto> GetAsync(Guid companyId, Guid scheduleId, CancellationToken ct);
    Task<TestCompanyScheduleRunDto> GetRunAsync(Guid companyId, Guid scheduleId, Guid occurrenceId, CancellationToken ct);
    Task<TestCompanyScheduleDto> CreateAsync(Guid companyId, CreateTestCompanyScheduleRequest request, CancellationToken ct);
    Task<TestCompanyScheduleDto> UpdateAsync(Guid companyId, Guid scheduleId, UpdateTestCompanyScheduleRequest request, CancellationToken ct);
    Task<TestCompanyScheduleDto> StartAsync(Guid companyId, Guid scheduleId, TestCompanyScheduleCommand request, CancellationToken ct);
    Task<TestCompanyScheduleDto> PauseAsync(Guid companyId, Guid scheduleId, PauseTestCompanyScheduleRequest request, CancellationToken ct);
    Task<TestCompanyScheduleDto> RecoverAsync(Guid companyId, Guid scheduleId, Guid occurrenceId, CancellationToken ct);
}

// Owning capabilities bridge typed P01 executors to the scheduler. No business rules live in the timer.
public interface ITestCompanyScheduledScenario
{
    TestCompanyDefinitionIdentity Identity { get; }
    int RecordCount(TestCompanyScheduleInput input);
    Task ValidateAsync(TestCompanyExecutionEnvelope envelope, TestCompanyScheduleInput input, CancellationToken ct);
    Task<Guid> ExecuteAsync(TestCompanyExecutionEnvelope envelope, TestCompanyScheduleInput input, CancellationToken ct);
}

public interface ITestCompanyScheduleProcessor
{
    Task TickAsync(CancellationToken ct);
    Task ProcessCompanyAsync(Guid companyId, CancellationToken ct);
}
