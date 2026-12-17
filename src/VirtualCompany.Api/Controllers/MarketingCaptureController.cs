using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Marketing;
using VirtualCompany.CaptureTransport;
using VirtualCompany.Infrastructure.Tenancy;

namespace VirtualCompany.Api.Controllers;

[ApiController]
public sealed class CaptureWorkstationController(CaptureBridgeRelay relay) : ControllerBase
{
    [HttpGet("api/marketing/capture-bridge/{workstationCompany:guid}")]
    [AllowAnonymous]
    public async Task<IActionResult> Connect(Guid workstationCompany, CancellationToken ct)
    {
        if (!Request.IsHttps && (HttpContext.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address)))
            return StatusCode(403);
        if (!relay.CanConnect(workstationCompany, Request.Headers.Authorization)) return Unauthorized();
        if (!HttpContext.WebSockets.IsWebSocketRequest || !HttpContext.WebSockets.WebSocketRequestedProtocols.Contains(CaptureProtocol.Subprotocol))
            return BadRequest();
        using var socket = await HttpContext.WebSockets.AcceptWebSocketAsync(CaptureProtocol.Subprotocol);
        await relay.ConnectAsync(workstationCompany, socket, ct);
        return new EmptyResult();
    }
}

[ApiController]
[Route("api/marketing/capture/agents/{agentId:guid}")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
[RequireCompanyContext]
[TypeFilter(typeof(MarketingResponsibilityFilter))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class MarketingCaptureController(CaptureBridgeRelay relay, ICompanyContextAccessor context,
    IMarketingAgentAccessGuard agents, IMarketingCaptureAudit audit) : ControllerBase
{
    [HttpGet("{operation}/{id:guid?}")]
    public Task<IActionResult> Read(Guid agentId, string operation, Guid? id, CancellationToken ct) =>
        ForwardAsync(agentId, new(operation, id), ct);

    [HttpPost("{operation}/{key:guid}/{id:guid?}")]
    [Authorize(Policy = CompanyPolicies.CompanyManager)]
    [RequestSizeLimit(CaptureCall.MaxImportBytes)]
    public Task<IActionResult> Write(Guid agentId, string operation, Guid key, Guid? id, [FromQuery] string? name, CancellationToken ct)
    {
        if (name is not null && (operation != "import" || name.Length > 200 ||
            name.Any(c => char.IsControl(c) || c is '/' or '\\'))) return Task.FromResult<IActionResult>(BadRequest());
        return ForwardAsync(agentId, new(operation, id, key, DisplayName: name), ct);
    }

    private async Task<IActionResult> ForwardAsync(Guid agentId, CaptureCall call, CancellationToken ct)
    {
        if (context.CompanyId is not Guid company || context.UserId is not Guid actor) return Forbid();
        if (call.Route() is null) return BadRequest();
        try { await agents.RequireActiveMarketingAgentAsync(company, agentId, ct); }
        catch (MarketingAgentAccessException) { return NotFound(); }
        if (call.Operation == "video" && Request.Headers.TryGetValue("Range", out var raw))
        {
            if (raw.Count != 1 || raw[0]?.Length > 80 || !RangeHeaderValue.TryParse(raw[0], out var range) ||
                !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase) || range.Ranges.Count != 1 ||
                range.Ranges.Single() is {From: null, To: 0})
                return StatusCode(StatusCodes.Status416RangeNotSatisfiable);
            range.Unit = "bytes";
            call = call with {Range = range.ToString()};
        }
        if (call.HasInput && Request.ContentLength > call.InputLimit) return StatusCode(413);
        if (call.HasInput && call.Operation != "import" && !Request.HasJsonContentType()) return StatusCode(415);
        var dispatch = call with { Actor = actor };
        if (call.Mutation is not Guid key)
        {
            await relay.ForwardAsync(company, dispatch, HttpContext, ct);
            return new EmptyResult();
        }
        var attempt = new MarketingCaptureAttempt(company, actor, agentId, call.Operation, key, call.Target, Guid.NewGuid());
        await audit.RequestedAsync(attempt, ct);
        var result = new CaptureDispatchResult(CaptureDispatchOutcome.OutcomeUnknown, null);
        try { result = await relay.ForwardAsync(company, dispatch, HttpContext, ct); }
        finally { await audit.FinishAsync(attempt, result); }
        return new EmptyResult();
    }
}
