using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Infrastructure.Observability;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("api/marketing/recording-processing")]
[Authorize(Policy = CompanyPolicies.CompanyManager)]
[RequireCompanyContext]
[TypeFilter(typeof(MarketingResponsibilityFilter))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class MarketingRecordingProcessingController(ICompanyContextAccessor context, IRecordingProcessingService processing,
    ILogger<MarketingRecordingProcessingController> logger) : ControllerBase
{
    [HttpGet("configuration")]
    public RecordingProcessingConfiguration Configuration() => processing.Configuration();

    [HttpPost("jobs")]
    [EnableRateLimiting(PlatformRateLimitPolicyNames.Tasks)]
    [RequestSizeLimit(512 * 1024)]
    public Task<IActionResult> Create(RecordingProcessingRequest request, CancellationToken ct) =>
        ExecuteAsync(async owner => Ok(await processing.CreateAsync(owner, request, ct)));

    [HttpGet("jobs/{id:guid}")]
    public Task<IActionResult> Get(Guid id, CancellationToken ct) =>
        ExecuteAsync(async owner => Ok(await processing.GetAsync(owner, id, ct)));

    [HttpPut("jobs/{id:guid}/tracks/{trackId}")]
    [RequestSizeLimit(4 * 1024 * 1024)]
    public Task<IActionResult> Upload(Guid id, string trackId, [FromQuery] long offset, CancellationToken ct) => ExecuteAsync(async owner =>
    {
        if (!string.Equals(Request.ContentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase) ||
            Request.ContentLength is not (> 0 and <= 4 * 1024 * 1024)) throw new RecordingProcessingException("invalid_chunk");
        return Ok(await processing.UploadAsync(owner, id, trackId, offset, Request.Body, (int)Request.ContentLength.Value, ct));
    });

    [HttpPost("jobs/{id:guid}/start")]
    [EnableRateLimiting(PlatformRateLimitPolicyNames.Tasks)]
    public Task<IActionResult> Start(Guid id, CancellationToken ct) =>
        ExecuteAsync(async owner => Ok(await processing.StartAsync(owner, id, ct)));

    [HttpDelete("jobs/{id:guid}")]
    public Task<IActionResult> Cancel(Guid id, CancellationToken ct) =>
        ExecuteAsync(async owner => Ok(await processing.CancelAsync(owner, id, ct)));

    [HttpGet("jobs/{id:guid}/video")]
    public Task<IActionResult> Video(Guid id, CancellationToken ct) =>
        ExecuteAsync(async owner => File(await processing.OpenVideoAsync(owner, id, ct), "video/mp4",
            fileDownloadName: "recording.mp4", enableRangeProcessing: true));

    private async Task<IActionResult> ExecuteAsync(Func<RecordingProcessingOwner, Task<IActionResult>> action)
    {
        if (context.CompanyId is not Guid company || context.UserId is not Guid user || company == Guid.Empty || user == Guid.Empty)
            return Forbid();
        try { return await action(new(company, user)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException && !HttpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogWarning("Record request could not access its media volume ({FailureType}).", error.GetType().Name);
            return Problem(statusCode: 503, detail: CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv"
                ? "Inspelningslagringen är tillfälligt otillgänglig. Försök igen senare."
                : "Recording storage is temporarily unavailable. Try again later.",
                extensions: new Dictionary<string, object?> { ["code"] = "storage_unavailable" });
        }
        catch (RecordingProcessingException error)
        {
            var (status, english, swedish) = error.Code switch
            {
                "not_found" => (404, "This recording job is unavailable or has expired.", "Inspelningsjobbet är inte tillgängligt eller har löpt ut."),
                "invalid_request" => (400, "Review the original tracks and the selected edit.", "Granska originalspåren och den valda redigeringen."),
                "invalid_chunk" => (400, "The uploaded track data is invalid.", "Den uppladdade spårinformationen är ogiltig."),
                "too_large" => (413, "The original tracks exceed the server limit.", "Originalspåren överskrider serverns gräns."),
                "unavailable" => (503, "This server operation is unavailable.", "Serveråtgärden är inte tillgänglig."),
                "capacity" => (429, "The media server is full. Remove an existing job or try later.", "Medieservern är full. Ta bort ett befintligt jobb eller försök senare."),
                "busy" => (503, "The server is updating this job. Try again shortly.", "Servern uppdaterar jobbet. Försök igen om en stund."),
                _ => (409, "The upload and the server job differ. Refresh its status before continuing.",
                    "Uppladdningen och serverjobbet skiljer sig åt. Uppdatera status innan du fortsätter.")
            };
            return Problem(statusCode: status,
                detail: CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv" ? swedish : english,
                extensions: new Dictionary<string, object?> { ["code"] = error.Code });
        }
    }
}
