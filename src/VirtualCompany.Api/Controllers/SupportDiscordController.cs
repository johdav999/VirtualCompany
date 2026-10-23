using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Support;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Support;

namespace VirtualCompany.Api.Controllers;

[ApiController, Route("api/support/discord"), Authorize(Policy = CompanyPolicies.CompanyAdmin), RequireCompanyContext]
public sealed class SupportDiscordController(ICompanyContextAccessor context, ISupportDiscordConnectionService service) : ControllerBase
{
    [HttpGet] public Task<ActionResult<SupportDiscordSettings>> Get(CancellationToken ct) => Call(() => service.GetAsync(Company, Actor, ct));
    [HttpPost("installation")] public Task<ActionResult<SupportDiscordInstallLink>> Install(CancellationToken ct) => Call(() => service.StartInstallationAsync(Company, Actor, ct));
    [HttpPost("refresh")] public Task<ActionResult<SupportDiscordSettings>> Refresh(CancellationToken ct) => Call(() => service.RefreshAsync(Company, Actor, ct));
    [HttpPost("settings")] public Task<ActionResult<SupportDiscordSettings>> Configure(ConfigureSupportDiscordRequest input, CancellationToken ct) => Call(() => service.ConfigureAsync(Company, Actor, input, ct));
    [HttpPost("disconnect")] public Task<ActionResult<SupportDiscordSettings>> Disconnect(SupportDiscordVersionRequest input, CancellationToken ct) => Call(() => service.DisconnectAsync(Company, Actor, input.Version, ct));
    private Guid Company => context.CompanyId ?? throw new UnauthorizedAccessException();
    private Guid Actor => context.UserId ?? throw new UnauthorizedAccessException();
    private async Task<ActionResult<T>> Call<T>(Func<Task<T>> action)
    {
        try { return Ok(await action()); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (SupportDiscordException ex) { return Problem(statusCode: ex.Retryable ? 503 : 409, title: "Discord connection needs attention", detail: ex.Message, extensions: new Dictionary<string, object?> { ["code"] = ex.Code }); }
        catch (InvalidOperationException) { return Problem(statusCode: 409, title: "Discord connection changed", detail: "Reload the current connection before saving another change."); }
    }
}

[ApiController, Route("api/support/discord/cases"), Authorize(Policy = CompanyPolicies.CompanyMember), RequireCompanyContext, TypeFilter(typeof(SupportResponsibilityFilter))]
public sealed class SupportDiscordCasesController(ICompanyContextAccessor context, ISupportDiscordProcessor processor) : ControllerBase
{
    [HttpGet("{caseId:guid}")]
    public async Task<ActionResult<SupportDiscordTicketDto>> Get(Guid caseId, CancellationToken ct)
    { var result = await processor.GetTicketAsync(context.CompanyId!.Value, caseId, ct); return result is null ? NotFound() : Ok(result); }
    [HttpPost("{caseId:guid}/recover")]
    public async Task<ActionResult<SupportDiscordTicketDto>> Recover(Guid caseId, CancellationToken ct)
    {
        try { var result = await processor.RecoverAsync(context.CompanyId!.Value, context.UserId!.Value, caseId, ct); return result is null ? NotFound() : Ok(result); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (SupportDiscordException ex) { return Problem(statusCode: 409, title: "Discord ticket needs attention", detail: ex.Message); }
    }
}
