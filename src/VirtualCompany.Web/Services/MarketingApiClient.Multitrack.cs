using System.Net.Http.Json;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Web.Services;

public sealed partial class MarketingApiClient
{
    private static string CapturePath(Guid agent, string operation, Guid? target = null) =>
        $"api/marketing/capture/agents/{agent:D}/{operation}" + (target is Guid id ? $"/{id:D}" : "");

    public async Task<T> ReadCaptureAsync<T>(Guid company, Guid agent, string operation, Guid? target, CancellationToken ct)
    {
        EnsureOnline();
        using var response = await transport.SendAsync(company, HttpMethod.Get, CapturePath(agent, operation, target), null, ct);
        return await CaptureResponseAsync<T>(response, ct);
    }

    public async Task<T> WriteCaptureAsync<T>(Guid company, Guid agent, string operation, Guid key,
        Guid? target, HttpContent? input, CancellationToken ct)
    {
        EnsureOnline();
        var uri = CapturePath(agent, operation, key) + (target is Guid id ? $"/{id:D}" : "");
        if (operation == "import" && input?.Headers.ContentDisposition?.FileNameStar is { Length: > 0 } fileName)
            uri += "?name=" + Uri.EscapeDataString(Path.GetFileName(fileName));
        using var response = await transport.SendAsync(company, HttpMethod.Post, uri, input, ct);
        return await CaptureResponseAsync<T>(response, ct);
    }

    private static async Task<T> CaptureResponseAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode) throw new HttpRequestException(null, null, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct) ?? throw new InvalidDataException();
    }
}
