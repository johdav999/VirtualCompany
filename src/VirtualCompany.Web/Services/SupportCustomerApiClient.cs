using System.Net.Http.Json;
using VirtualCompany.Application.Support;

namespace VirtualCompany.Web.Services;

public sealed class SupportCustomerApiClient(ICompanyApiTransport transport)
{
    public Task<SupportCustomerAccessState> AccessAsync(Guid company, Guid id, CancellationToken ct) =>
        ReadAsync<SupportCustomerAccessState>(company, HttpMethod.Get, $"cases/{id:D}", ct);
    public Task<SupportCustomerAccessState> ChangeAccessAsync(Guid company, Guid id, bool revoke, CancellationToken ct) =>
        ReadAsync<SupportCustomerAccessState>(company, HttpMethod.Post, $"cases/{id:D}/access?revoke={revoke}", ct);
    public async Task<SupportCustomerAccessState> AcknowledgeAsync(Guid company, Guid id, string preview, CancellationToken ct)
    {
        using var content = JsonContent.Create(preview);
        using var r = await transport.SendAsync(company, HttpMethod.Post, $"api/support/customer/cases/{id:D}/receipt", content, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SupportCustomerAccessState>(ct) ?? throw new InvalidDataException();
    }
    public Task<SupportCustomerFeedback> FeedbackAsync(Guid company, CancellationToken ct) =>
        ReadAsync<SupportCustomerFeedback>(company, HttpMethod.Get, "feedback", ct);
    public Task<SupportCustomerArticleManagement> ManageAsync(Guid company, CancellationToken ct) =>
        ReadAsync<SupportCustomerArticleManagement>(company, HttpMethod.Get, "articles", ct);
    public Task PublishAsync(Guid company, SupportCustomerArticleInput input, CancellationToken ct) =>
        WriteAsync(company, HttpMethod.Post, "articles", input, ct);
    public Task WithdrawAsync(Guid company, Guid id, CancellationToken ct) =>
        WriteAsync(company, HttpMethod.Delete, $"articles/{id:D}", null, ct);

    private async Task<T> ReadAsync<T>(Guid company, HttpMethod method, string path, CancellationToken ct)
    {
        using var r = await transport.SendAsync(company, method, "api/support/customer/" + path, null, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<T>(ct) ?? throw new InvalidDataException();
    }

    private async Task WriteAsync(Guid company, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var content = body is null ? null : JsonContent.Create(body);
        using var r = await transport.SendAsync(company, method, "api/support/customer/" + path, content, ct);
        r.EnsureSuccessStatusCode();
    }
}

public sealed class PublicSupportCustomerApiClient(HttpClient http) : IDisposable
{
    public Task<SupportCustomerCaseView> CaseAsync(string token, CancellationToken ct) =>
        ReadAsync<SupportCustomerCaseView>("case", token, ct);
    public Task<IReadOnlyList<SupportCustomerArticleView>> FindAsync(Guid company, string? query, CancellationToken ct) =>
        ReadAsync<IReadOnlyList<SupportCustomerArticleView>>($"{company:D}/articles?q={Uri.EscapeDataString(query ?? "")}", null, ct);
    public Task ReplyAsync(string token, SupportCustomerReplyRequest input, CancellationToken ct) =>
        WriteAsync("case/replies", token, input, ct);
    public Task RateAsync(string token, int score, CancellationToken ct) =>
        WriteAsync("case/rating", token, new SupportCustomerRatingRequest(score), ct);

    private async Task<T> ReadAsync<T>(string path, string? token, CancellationToken ct)
    {
        using var req = Request(HttpMethod.Get, path, token);
        using var response = await http.SendAsync(req, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(ct) ?? throw new InvalidDataException();
    }

    private async Task WriteAsync(string path, string token, object body, CancellationToken ct)
    {
        using var req = Request(HttpMethod.Post, path, token);
        req.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(req, ct);
        response.EnsureSuccessStatusCode();
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string? token)
    {
        var request = new HttpRequestMessage(method, "api/public/support/" + path);
        if (!string.IsNullOrEmpty(token)) request.Headers.Add("X-Support-Case-Access", token);
        return request;
    }
    public void Dispose() => http.Dispose();
}
