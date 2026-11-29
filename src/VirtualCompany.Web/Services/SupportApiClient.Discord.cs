using VirtualCompany.Shared.Contracts.Support;

namespace VirtualCompany.Web.Services;
public sealed partial class SupportApiClient
{
    public async Task<SupportDiscordSettings> GetDiscordSettingsAsync(Guid company, CancellationToken ct = default) =>
        (await GetAsync<SupportDiscordSettings>(company, "api/support/discord", false, ct))!;
    public Task<SupportDiscordInstallLink> StartDiscordInstallationAsync(Guid company, CancellationToken ct = default) =>
        StartDiscordInstallationAsync(company, new(), ct);
    public Task<SupportDiscordInstallLink> StartDiscordInstallationAsync(Guid company, SupportDiscordInstallationRequest input, CancellationToken ct = default) =>
        SendAsync<SupportDiscordInstallationRequest, SupportDiscordInstallLink>(company, HttpMethod.Post, "api/support/discord/installation", input, ct);
    public Task<SupportDiscordSettings> RefreshDiscordAsync(Guid company, CancellationToken ct = default) =>
        SendAsync<object, SupportDiscordSettings>(company, HttpMethod.Post, "api/support/discord/refresh", new { }, ct);
    public Task<SupportDiscordSettings> ConfigureDiscordAsync(Guid company, ConfigureSupportDiscordRequest input, CancellationToken ct = default) =>
        SendAsync<ConfigureSupportDiscordRequest, SupportDiscordSettings>(company, HttpMethod.Post, "api/support/discord/settings", input, ct);
    public Task<SupportDiscordSettings> DisconnectDiscordAsync(Guid company, int version, CancellationToken ct = default) =>
        SendAsync<SupportDiscordVersionRequest, SupportDiscordSettings>(company, HttpMethod.Post, "api/support/discord/disconnect", new(version), ct);
    public Task<SupportDiscordTicketDto?> GetDiscordTicketAsync(Guid company, Guid supportCase, CancellationToken ct = default) =>
        GetAsync<SupportDiscordTicketDto>(company, $"api/support/discord/cases/{supportCase:D}", true, ct);
    public Task<SupportDiscordTicketDto> RecoverDiscordTicketAsync(Guid company, Guid supportCase, CancellationToken ct = default) =>
        SendAsync<object, SupportDiscordTicketDto>(company, HttpMethod.Post, $"api/support/discord/cases/{supportCase:D}/recover", new { }, ct);
}
