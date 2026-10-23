using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Web.Services;

public sealed partial class TestCompanyApiClient
{
    public Task<IReadOnlyList<TestCompanyScheduleCapabilityDto>> ScheduleCapabilitiesAsync(Guid company, CancellationToken ct = default) => SendAsync<IReadOnlyList<TestCompanyScheduleCapabilityDto>>(company, HttpMethod.Get, "schedules/capabilities", null, ct);
    public Task<IReadOnlyList<TestCompanyScheduleDto>> SchedulesAsync(Guid company, CancellationToken ct = default) => SendAsync<IReadOnlyList<TestCompanyScheduleDto>>(company, HttpMethod.Get, "schedules", null, ct);
    public Task<TestCompanyScheduleDto> ScheduleAsync(Guid company, Guid schedule, CancellationToken ct = default) => SendAsync<TestCompanyScheduleDto>(company, HttpMethod.Get, $"schedules/{schedule:D}", null, ct);
    public Task<TestCompanyScheduleDto> CreateScheduleAsync(Guid company, CreateTestCompanyScheduleRequest request, CancellationToken ct = default) => SendAsync<TestCompanyScheduleDto>(company, HttpMethod.Post, "schedules", request, ct);
    public Task<TestCompanyScheduleDto> UpdateScheduleAsync(Guid company, Guid schedule, UpdateTestCompanyScheduleRequest request, CancellationToken ct = default) => SendAsync<TestCompanyScheduleDto>(company, HttpMethod.Put, $"schedules/{schedule:D}", request, ct);
    public Task<TestCompanyScheduleDto> StartScheduleAsync(Guid company, Guid schedule, TestCompanyScheduleCommand request, CancellationToken ct = default) => SendAsync<TestCompanyScheduleDto>(company, HttpMethod.Post, $"schedules/{schedule:D}/start", request, ct);
    public Task<TestCompanyScheduleDto> PauseScheduleAsync(Guid company, Guid schedule, PauseTestCompanyScheduleRequest request, CancellationToken ct = default) => SendAsync<TestCompanyScheduleDto>(company, HttpMethod.Post, $"schedules/{schedule:D}/pause", request, ct);
    public Task<TestCompanyScheduleDto> RecoverOccurrenceAsync(Guid company, Guid schedule, Guid occurrence, CancellationToken ct = default) => SendAsync<TestCompanyScheduleDto>(company, HttpMethod.Post, $"schedules/{schedule:D}/occurrences/{occurrence:D}/recover", null, ct);
    public Task<TestCompanyScheduleRunDto> ScheduleRunAsync(Guid company, Guid schedule, Guid occurrence, CancellationToken ct = default) => SendAsync<TestCompanyScheduleRunDto>(company, HttpMethod.Get, $"schedules/{schedule:D}/occurrences/{occurrence:D}/run", null, ct);
    public Task<TestCompanyResetPreviewDto> ResetPreviewAsync(Guid company, CancellationToken ct = default) => SendAsync<TestCompanyResetPreviewDto>(company, HttpMethod.Get, "reset-preview", null, ct);
    public Task<TestCompanyResetPreviewDto> SaveResetPreviewAsync(Guid company, CancellationToken ct = default) => SendAsync<TestCompanyResetPreviewDto>(company, HttpMethod.Post, "reset-previews", null, ct);
    public Task<TestCompanyResetProgressDto> ConfirmResetAsync(Guid company, ConfirmTestCompanyResetRequest request, CancellationToken ct = default) => SendAsync<TestCompanyResetProgressDto>(company, HttpMethod.Post, "resets", request, ct);
    public Task<IReadOnlyList<TestCompanyResetProgressDto>> ResetsAsync(Guid company, CancellationToken ct = default) => SendAsync<IReadOnlyList<TestCompanyResetProgressDto>>(company, HttpMethod.Get, "resets", null, ct);
    public Task<TestCompanyResetProgressDto> ResetAsync(Guid company, Guid reset, CancellationToken ct = default) => SendAsync<TestCompanyResetProgressDto>(company, HttpMethod.Get, $"resets/{reset:D}", null, ct);
    public Task<TestCompanyResetProgressDto> RecoverResetAsync(Guid company, Guid reset, CancellationToken ct = default) => SendAsync<TestCompanyResetProgressDto>(company, HttpMethod.Post, $"resets/{reset:D}/recover", null, ct);
}
