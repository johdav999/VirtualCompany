using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Support;

namespace VirtualCompany.Api.Controllers;

[ApiController, AllowAnonymous, Route("api/public/support"), EnableRateLimiting(SupportCustomerApiRegistration.AccessPolicy)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SupportCustomerPortalController(ISupportCustomerPortal portal, ISupportCustomerArticles articles) : ControllerBase
{
    // The browser keeps the capability in its URL fragment. It reaches the API only in this request header.
    private string Token => Request.Headers["X-Support-Case-Access"].Count == 1 ? Request.Headers["X-Support-Case-Access"].ToString() : "";

    [HttpGet("case")]
    public Task<IActionResult> ViewCase(CancellationToken ct) => Run(async () => Ok(await portal.ViewAsync(Token, ct)));

    [HttpPost("case/replies"), RequestSizeLimit(56000)]
    public Task<IActionResult> Reply(SupportCustomerReplyRequest input, CancellationToken ct) => Run(async () =>
    {
        await portal.ReplyAsync(Token, input, ct);
        return NoContent();
    });

    [HttpPost("case/rating"), RequestSizeLimit(1024)]
    public Task<IActionResult> Rate(SupportCustomerRatingRequest input, CancellationToken ct) => Run(async () =>
    {
        await portal.RateAsync(Token, input.Score, ct);
        return NoContent();
    });

    [HttpGet("{companyId:guid}/articles")]
    public Task<IActionResult> Articles(Guid companyId, [FromQuery] string? q, CancellationToken ct) =>
        Run(async () => Ok(await articles.FindAsync(companyId, q, ct)));

    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (ArgumentException) { return BadRequest(); }
        catch (InvalidOperationException ex) when (ex.Message is "already_rated" or "case_open") { return Conflict(); }
        catch (DbUpdateConcurrencyException) { return Conflict(); }
    }
}
