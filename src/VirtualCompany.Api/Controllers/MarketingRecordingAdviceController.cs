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
[Route("api/marketing/recordings/agents/{agentId:guid}")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
[RequireCompanyContext]
[TypeFilter(typeof(MarketingResponsibilityFilter))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class MarketingRecordingAdviceController(ICompanyContextAccessor context,
    IMarketingRecordingAdviceService advice, IMarketingRecordingNarrationService narration) : ControllerBase
{
    [HttpPost("plan")]
    [EnableRateLimiting(PlatformRateLimitPolicyNames.Tasks)]
    [RequestSizeLimit(20_000)]
    public Task<ActionResult<MarketingRecordingPlan>> Plan(Guid agentId, MarketingRecordingPlanRequest request, CancellationToken ct) =>
        ExecuteAsync((companyId, actorId) => advice.PlanAsync(companyId, agentId, actorId, request, ct));

    [HttpPost("cut")]
    [EnableRateLimiting(PlatformRateLimitPolicyNames.Tasks)]
    [RequestSizeLimit(1_200_000)]
    public Task<ActionResult<MarketingRecordingCut>> RecommendCut(Guid agentId, MarketingRecordingCutRequest request, CancellationToken ct) =>
        ExecuteAsync((companyId, actorId) => advice.RecommendCutAsync(companyId, agentId, actorId, request, ct));

    [HttpGet("narration")]
    [Authorize(Policy = CompanyPolicies.CompanyManager)]
    public Task<ActionResult<MarketingRecordingNarrationConfiguration>> NarrationConfiguration(Guid agentId, CancellationToken ct) =>
        ExecuteAsync((companyId, _) => narration.GetConfigurationAsync(companyId, agentId, ct));

    [HttpPost("critique")]
    [Authorize(Policy = CompanyPolicies.CompanyManager)]
    [EnableRateLimiting(PlatformRateLimitPolicyNames.Tasks)]
    [RequestSizeLimit(16000)]
    public Task<ActionResult<MarketingRenderCritique>> Critique(Guid agentId, MarketingRenderCritiqueRequest request,
        [FromServices] CaptureBridgeRelay relay, CancellationToken ct) =>
        ExecuteAsync((companyId, actorId) => advice.CritiqueRenderAsync(companyId, agentId, actorId, request, relay, ct));

    [HttpPost("narration")]
    [Authorize(Policy = CompanyPolicies.CompanyManager)]
    [EnableRateLimiting(PlatformRateLimitPolicyNames.Tasks)]
    [RequestSizeLimit(8_000)]
    public Task<ActionResult<byte[]>> GenerateNarration(Guid agentId, MarketingRecordingNarrationRequest request, CancellationToken ct) =>
        ExecuteAsync((companyId, actorId) => narration.GenerateAsync(companyId, agentId, actorId, request, ct),
            audio => File(audio, "audio/wav", "narration.wav"));

    private async Task<ActionResult<T>> ExecuteAsync<T>(Func<Guid, Guid, Task<T>> run, Func<T, ActionResult>? render = null)
    {
        if (context.CompanyId is not Guid companyId || companyId == Guid.Empty ||
            context.UserId is not Guid actorId || actorId == Guid.Empty)
            return Forbid();

        try
        {
            var result = await run(companyId, actorId);
            return render is null ? Ok(result) : render(result);
        }
        catch (MarketingAgentAccessException) { return NotFound(); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (MarketingRecordingAdviceException error)
        {
            var (status, english, swedish) = error.Code switch
            {
                MarketingRecordingAdviceException.InvalidInput => (400,
                    "Review the recording brief, target length and timeline evidence before trying again.",
                    "Kontrollera inspelningsbeskrivningen, önskad längd och tidslinjens underlag innan du försöker igen."),
                MarketingRecordingAdviceException.FrameConsentRequired => (400,
                    "Confirm that the brief and sampled export frames may be sent to the configured AI provider.",
                    "Godkänn att beskrivningen och bildrutor från exporten får skickas till den konfigurerade AI-tjänsten."),
                MarketingRecordingAdviceException.ExportChanged => (409,
                    "Refresh the rendered version and review its current checksum before requesting feedback.",
                    "Uppdatera den renderade versionen och kontrollera dess aktuella kontrollsumma innan du begär återkoppling."),
                MarketingRecordingAdviceException.ExportUnavailable => (503,
                    "The workstation could not provide verified frames for this export.",
                    "Arbetsstationen kunde inte tillhandahålla verifierade bildrutor från exporten."),
                MarketingRecordingAdviceException.UnusableDraft => (422,
                    "The draft did not fit the recording. Try again or keep editing manually.",
                    "Utkastet passade inte inspelningen. Försök igen eller fortsätt redigera manuellt."),
                MarketingRecordingAdviceException.NarrationReviewRequired => (400,
                    "Review the script, keep it under 650 characters and confirm use of the voice provider.",
                    "Granska manuset, håll det under 650 tecken och godkänn användning av rösttjänsten."),
                MarketingRecordingAdviceException.NarrationUnusable => (422,
                    "The generated audio could not be verified against the script. Shorten the script or record your own voice-over.",
                    "Ljudet kunde inte verifieras mot manuset. Korta ned manuset eller spela in en egen berättarröst."),
                MarketingRecordingAdviceException.NarrationUnavailable => (503,
                    "Voice generation is unavailable. You can record your own voice-over.",
                    "Röstgenerering är inte tillgänglig. Du kan spela in en egen berättarröst."),
                MarketingRecordingAdviceException.NarrationOutcomeUnknown => (503,
                    "Voice generation ended without a confirmed result. A new request may incur another provider charge.",
                    "Röstgenereringen avslutades utan ett bekräftat resultat. En ny begäran kan medföra en ny avgift från leverantören."),
                _ => (503, "The Marketing Agent is temporarily unavailable. Try again later.",
                    "Marknadsagenten är tillfälligt otillgänglig. Försök igen senare.")
            };
            var detail = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv" ? swedish : english;
            return Problem(detail: detail, statusCode: status,
                extensions: new Dictionary<string, object?> { ["code"] = error.Code });
        }
    }
}
