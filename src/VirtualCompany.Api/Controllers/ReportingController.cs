using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("internal/companies/{companyId:guid}/reports")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
[RequireCompanyContext]
public sealed class ReportingController(IReportingService reports, ICurrentUserAccessor currentUser) : ControllerBase
{
    private Guid Actor => currentUser.UserId ?? throw new UnauthorizedAccessException();

    [HttpGet("monitor-grants")]
    [Authorize(Policy = CompanyPolicies.FinanceView)]
    public Task<ActionResult<IReadOnlyList<ReportMonitorGrantOption>>> MonitorGrants(Guid companyId,
        [FromServices] IReportMonitorGrantReader grants, CancellationToken ct)
        => Respond(() => grants.ListAsync(companyId, ct));

    [HttpGet("catalog")]
    public Task<ActionResult<IReadOnlyList<ReportCatalogEntry>>> Catalog(Guid companyId, [FromQuery] string? module, CancellationToken ct)
        => Respond(() => reports.GetCatalogAsync(companyId, Actor, module, ct));

    [HttpPost("preview/{reportKey}")]
    public Task<ActionResult<ReportResult>> Preview(Guid companyId, string reportKey, ReportParameters parameters, CancellationToken ct)
        => Respond(() => reports.PreviewAsync(companyId, Actor, reportKey, parameters, ct));

    [HttpPost("runs")]
    public Task<ActionResult<ReportRunDetail>> Generate(Guid companyId, GenerateReportRequest request, CancellationToken ct)
        => Respond(() => reports.GenerateAsync(companyId, Actor, request, ct));

    [HttpGet("runs")]
    public Task<ActionResult<IReadOnlyList<ReportRunSummary>>> History(Guid companyId, [FromQuery] string? module,
        [FromQuery] int skip = 0, [FromQuery] int take = 50, CancellationToken ct = default)
        => Respond(() => reports.GetHistoryAsync(companyId, Actor, module, skip, take, ct));

    [HttpGet("runs/{runId:guid}")]
    public Task<ActionResult<ReportRunDetail>> Run(Guid companyId, Guid runId, CancellationToken ct)
        => Respond(() => reports.GetRunAsync(companyId, Actor, runId, ct));

    [HttpGet("runs/{runId:guid}/export")]
    public async Task<IActionResult> Export(Guid companyId, Guid runId, [FromQuery] string format, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var file = await reports.ExportAsync(companyId, Actor, runId, format, ct);
            Response.Headers["X-Content-Checksum"] = file.Checksum;
            return File(file.Content, file.ContentType, file.FileName);
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (ArgumentException error) { return Invalid(error); }
        catch (ReportingException error) { return Failure(error); }
    }

    [HttpGet("schedules")]
    public Task<ActionResult<IReadOnlyList<ReportScheduleSummary>>> Schedules(Guid companyId, CancellationToken ct)
        => Respond(() => reports.GetSchedulesAsync(companyId, Actor, ct));

    [HttpPost("schedules")]
    public Task<ActionResult<ReportScheduleSummary>> CreateSchedule(Guid companyId, ReportScheduleRequest request, CancellationToken ct)
        => Respond(() => reports.SaveScheduleAsync(companyId, Actor, null, request, ct));

    [HttpPut("schedules/{scheduleId:guid}")]
    public Task<ActionResult<ReportScheduleSummary>> UpdateSchedule(Guid companyId, Guid scheduleId, ReportScheduleRequest request, CancellationToken ct)
        => Respond(() => reports.SaveScheduleAsync(companyId, Actor, scheduleId, request, ct));

    private async Task<ActionResult<T>> Respond<T>(Func<Task<T>> action)
    {
        Response.Headers.CacheControl = "no-store";
        try { return Ok(await action()); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (ArgumentException error) { return Invalid(error); }
        catch (ReportingException error) { return Failure(error); }
    }

    private ObjectResult Invalid(ArgumentException error) => Problem(statusCode: 400, title: ReportProblemText.For("Invalid report request"), detail: ReportProblemText.For(error.Message));
    private ObjectResult Failure(ReportingException error) => Problem(statusCode: error.Conflict ? 409 : 422,
        title: ReportProblemText.For("Report request could not be completed"), detail: ReportProblemText.For(error.Message), extensions: new Dictionary<string, object?> { ["code"] = error.Code });
}
