using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Chat;
using VirtualCompany.Infrastructure.Tenancy;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("api/companies/{companyId:guid}/agent-chat")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
[RequireCompanyContext]
public sealed class SharedAgentChatController(ISharedAgentChatService chat) : ControllerBase
{
    [HttpGet]
    [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<ActionResult<SharedAgentChatPageDto>> Get(
        Guid companyId, [FromQuery] DateTimeOffset? before, [FromQuery] Guid? beforeId, CancellationToken cancellationToken)
    {
        try { return Ok(await chat.GetAsync(companyId, before, beforeId, cancellationToken)); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (DirectChatValidationException ex) { return ChatValidationProblem(ex); }
    }

    [HttpPost]
    public async Task<IActionResult> Send(Guid companyId, SendSharedAgentChatMessageCommand command, CancellationToken cancellationToken)
    {
        try
        {
            return Accepted(await chat.SendAsync(companyId, command, cancellationToken));
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (DirectChatValidationException ex) { return ChatValidationProblem(ex); }
    }

    [HttpGet("answers/{clientRequestId:guid}/stream")]
    [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> StreamAnswer(Guid companyId, Guid clientRequestId, CancellationToken cancellationToken,
        [FromQuery] bool includeProgress = false)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(90));
        var ct = lifetime.Token;
        try
        {
            var updates = await chat.OpenAnswerStreamAsync(companyId, clientRequestId, ct);
            Response.ContentType = "text/event-stream";
            Response.Headers["X-Accel-Buffering"] = "no";
            HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            await Response.WriteAsync(": connected\n\n", ct);
            await Response.Body.FlushAsync(ct);

            await foreach (var update in updates.WithCancellation(ct))
            {
                if (!includeProgress && update.Progress.HasValue)
                    continue;

                var json = JsonSerializer.Serialize(update, JsonSerializerOptions.Web);
                await Response.WriteAsync($"data: {json}\n\n", ct);
                await Response.Body.FlushAsync(ct);
            }
        }
        catch (UnauthorizedAccessException) when (!Response.HasStarted) { return Forbid(); }
        catch (KeyNotFoundException) when (!Response.HasStarted) { return NotFound(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        return new EmptyResult();
    }

    private ActionResult ChatValidationProblem(DirectChatValidationException exception) =>
        ValidationProblem(new ValidationProblemDetails(exception.Errors.ToDictionary(pair => pair.Key, pair => pair.Value)));
}
