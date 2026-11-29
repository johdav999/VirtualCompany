using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Web.Services;

public sealed record ReportDownloadViewModel(string FileName, string ContentType, byte[] Content);

internal sealed class ReportingApiException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

public sealed class ReportingApiClient(ICompanyApiTransport transport, bool offline = false)
{
    public Task<IReadOnlyList<ReportMonitorGrantOption>> MonitorGrantsAsync(Guid company, CancellationToken ct) =>
        SendAsync<IReadOnlyList<ReportMonitorGrantOption>>(company, HttpMethod.Get, "/monitor-grants", null, ct);

    public Task<IReadOnlyList<ReportCatalogEntry>> CatalogAsync(Guid company, CancellationToken ct) =>
        SendAsync<IReadOnlyList<ReportCatalogEntry>>(company, HttpMethod.Get, "/catalog?module=finance", null, ct);

    public Task<ReportResult> PreviewAsync(Guid company, string key, ReportParameters parameters, CancellationToken ct) =>
        SendAsync<ReportResult>(company, HttpMethod.Post, $"/preview/{Uri.EscapeDataString(key)}", parameters, ct);

    public async Task<ReportRunDetail> GenerateAsync(Guid company, GenerateReportRequest request, CancellationToken ct) =>
        Validate(await SendAsync<ReportRunDetail>(company, HttpMethod.Post, "/runs", request, ct), company);

    public async Task<IReadOnlyList<ReportRunSummary>> HistoryAsync(Guid company, int skip, CancellationToken ct)
    {
        var result = await SendAsync<IReadOnlyList<ReportRunSummary>>(company, HttpMethod.Get,
            $"/runs?module=finance&skip={skip}&take=25", null, ct);
        if (result.Any(x => x.CompanyId != company)) throw new InvalidDataException("Report history has inconsistent company context.");
        return result;
    }

    public async Task<ReportRunDetail> RunAsync(Guid company, Guid id, CancellationToken ct) =>
        Validate(await SendAsync<ReportRunDetail>(company, HttpMethod.Get, $"/runs/{id:D}", null, ct), company, id);

    public Task<IReadOnlyList<ReportScheduleSummary>> SchedulesAsync(Guid company, CancellationToken ct) =>
        SendAsync<IReadOnlyList<ReportScheduleSummary>>(company, HttpMethod.Get, "/schedules", null, ct);

    public Task<ReportScheduleSummary> SaveScheduleAsync(Guid company, Guid? id, ReportScheduleRequest request, CancellationToken ct) =>
        SendAsync<ReportScheduleSummary>(company, id.HasValue ? HttpMethod.Put : HttpMethod.Post,
            id.HasValue ? $"/schedules/{id:D}" : "/schedules", request, ct);

    public async Task<ReportDownloadViewModel> DownloadAsync(Guid company, Guid id, string format, CancellationToken ct)
    {
        using var response = await RequestAsync(company, HttpMethod.Get,
            $"/runs/{id:D}/export?format={Uri.EscapeDataString(format)}", null, ct);
        var filename = response.Content.Headers.ContentDisposition?.FileNameStar
            ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? $"report-{id:D}.{format}";
        return new(Path.GetFileName(filename), response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream",
            await response.Content.ReadAsByteArrayAsync(ct));
    }

    private async Task<T> SendAsync<T>(Guid company, HttpMethod method, string suffix, object? body, CancellationToken ct)
    {
        using var response = await RequestAsync(company, method, suffix, body, ct);
        try { return await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct) ?? throw new InvalidDataException("The reporting response is empty."); }
        catch (JsonException) { throw new InvalidDataException("The reporting response could not be read. Refresh and retry."); }
    }

    private async Task<HttpResponseMessage> RequestAsync(Guid company, HttpMethod method, string suffix, object? body, CancellationToken ct)
    {
        if (company == Guid.Empty) throw new ArgumentException("Choose a company before opening reports.");
        if (offline) throw new ReportingApiException("offline", "Reports are unavailable in offline mode.");
        var response = await transport.SendAsync(company, method, $"internal/companies/{company:D}/reports{suffix}",
            body is null ? null : JsonContent.Create(body), ct);
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            var code = $"http_{(int)response.StatusCode}";
            var message = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Your current access does not permit this report. Refresh your company access or contact an administrator.",
                HttpStatusCode.NotFound => "This report is unavailable or you no longer have access to it.",
                HttpStatusCode.Conflict => "The report or schedule has changed. Refresh before retrying.",
                _ => "Reporting is unavailable. Retry the request."
            };
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity)
            {
                try
                {
                    using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                    if (problem.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
                        message = detail.GetString() ?? message;
                    if (problem.RootElement.TryGetProperty("code", out var problemCode) && problemCode.ValueKind == JsonValueKind.String)
                        code = problemCode.GetString() ?? code;
                }
                catch (JsonException) { }
            }
            throw new ReportingApiException(code, message);
        }
    }

    private static ReportRunDetail Validate(ReportRunDetail value, Guid company, Guid? id = null)
    {
        if (value.Summary.CompanyId != company || id.HasValue && value.Summary.Id != id)
            throw new InvalidDataException("The saved report has inconsistent company context.");
        return value;
    }
}
