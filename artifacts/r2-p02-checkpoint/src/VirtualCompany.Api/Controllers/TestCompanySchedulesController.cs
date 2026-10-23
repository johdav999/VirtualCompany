using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Companies;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("api/test-companies/{companyId:guid}/schedules")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
[RequireCompanyContext]
public sealed class TestCompanySchedulesController(ITestCompanyScheduleService schedules) : ControllerBase
{
    [HttpGet("capabilities")]
    public Task<ActionResult<IReadOnlyList<TestCompanyScheduleCapabilityDto>>> Capabilities(Guid companyId, CancellationToken ct) => Execute(() => schedules.CapabilitiesAsync(companyId, ct));
    [HttpGet]
    public Task<ActionResult<IReadOnlyList<TestCompanyScheduleDto>>> List(Guid companyId, CancellationToken ct) => Execute(() => schedules.ListAsync(companyId, ct));
    [HttpGet("{scheduleId:guid}")]
    public Task<ActionResult<TestCompanyScheduleDto>> Get(Guid companyId, Guid scheduleId, CancellationToken ct) => Execute(() => schedules.GetAsync(companyId, scheduleId, ct));
    [HttpPost]
    public Task<ActionResult<TestCompanyScheduleDto>> Create(Guid companyId, CreateTestCompanyScheduleRequest request, CancellationToken ct) => Execute(() => schedules.CreateAsync(companyId, request, ct));
    [HttpPut("{scheduleId:guid}")]
    public Task<ActionResult<TestCompanyScheduleDto>> Update(Guid companyId, Guid scheduleId, UpdateTestCompanyScheduleRequest request, CancellationToken ct) => Execute(() => schedules.UpdateAsync(companyId, scheduleId, request, ct));
    [HttpPost("{scheduleId:guid}/start")]
    public Task<ActionResult<TestCompanyScheduleDto>> Start(Guid companyId, Guid scheduleId, TestCompanyScheduleCommand request, CancellationToken ct) => Execute(() => schedules.StartAsync(companyId, scheduleId, request, ct));
    [HttpPost("{scheduleId:guid}/pause")]
    public Task<ActionResult<TestCompanyScheduleDto>> Pause(Guid companyId, Guid scheduleId, PauseTestCompanyScheduleRequest request, CancellationToken ct) => Execute(() => schedules.PauseAsync(companyId, scheduleId, request, ct));
    [HttpPost("{scheduleId:guid}/occurrences/{occurrenceId:guid}/recover")]
    public Task<ActionResult<TestCompanyScheduleDto>> Recover(Guid companyId, Guid scheduleId, Guid occurrenceId, CancellationToken ct) => Execute(() => schedules.RecoverAsync(companyId, scheduleId, occurrenceId, ct));
    [HttpGet("{scheduleId:guid}/occurrences/{occurrenceId:guid}/run")]
    public Task<ActionResult<TestCompanyScheduleRunDto>> Run(Guid companyId, Guid scheduleId, Guid occurrenceId, CancellationToken ct) => Execute(() => schedules.GetRunAsync(companyId, scheduleId, occurrenceId, ct));
    private async Task<ActionResult<T>> Execute<T>(Func<Task<T>> action)
    {
        try { return Ok(await action()); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TestCompanyException ex) { return Problem(statusCode: ex.Code == "schedule_not_found" ? 404 : 409, detail: ex.Message, extensions: new Dictionary<string, object?> { ["code"] = ex.Code }); }
    }
}
