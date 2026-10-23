using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Support;

namespace VirtualCompany.Api.Controllers;

[ApiController, AllowAnonymous, Route("api/support/discord")]
public sealed class SupportDiscordIngressController(ISupportDiscordInteractions interactions, ISupportDiscordConnectionService connections, IServiceScopeFactory scopes) : ControllerBase
{
    [HttpPost("interactions"), RequestSizeLimit(65536)]
    public async Task<IActionResult> Interact(CancellationToken ct)
    {
        using var memory = new MemoryStream(); var chunk = new byte[8192];
        while (true)
        {
            var count = await Request.Body.ReadAsync(chunk.AsMemory(), ct); if (count == 0) break;
            if (memory.Length + count > 65536) return StatusCode(413);
            memory.Write(chunk, 0, count);
        }
        var bytes = memory.ToArray();
        if (!interactions.Verify(bytes, Request.Headers["X-Signature-Ed25519"].ToString(), Request.Headers["X-Signature-Timestamp"].ToString())) return Unauthorized();
        try
        {
            var payload = JsonNode.Parse(bytes) as JsonObject; if (payload is null) return BadRequest();
            return Ok(await interactions.ReceiveAsync(payload, ct));
        }
        catch (JsonException) { return BadRequest(); }
        catch (SupportDiscordException ex) { return Problem(statusCode: 409, title: "Support request could not be accepted", detail: ex.Message); }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
    }
    [HttpGet("oauth/callback")]
    public async Task<IActionResult> Callback([FromQuery] string? state, [FromQuery] string? code, [FromQuery(Name = "guild_id")] string? guild, CancellationToken ct)
    {
        Guid? company = null; var success = false;
        try
        {
            if (string.IsNullOrWhiteSpace(state) || string.IsNullOrWhiteSpace(code)) return BadRequest("Discord installation was not authorised. Return to company Settings to connect again.");
            using var isolated = scopes.CreateScope();
            company = await isolated.ServiceProvider.GetRequiredService<ISupportDiscordConnectionService>().CompleteInstallationAsync(state, code, guild, ct); success = true;
        }
        catch (Exception ex) when (ex is SupportDiscordException or InvalidOperationException or UnauthorizedAccessException) { }
        var destination = connections.CallbackDestination(company, success);
        if (!Uri.TryCreate(destination, UriKind.Absolute, out var url) || url.Scheme != "https" && !(url.Scheme == "http" && url.IsLoopback))
            return Problem(statusCode: 409, title: "Discord installation needs attention", detail: "Return to company Settings and reconnect the Discord server.");
        return Redirect(destination);
    }
}
