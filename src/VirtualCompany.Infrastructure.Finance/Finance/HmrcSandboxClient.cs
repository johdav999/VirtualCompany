using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Finance;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class HmrcSandboxOptions
{
    public bool Enabled { get; set; }
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public string RedirectUri { get; set; } = "";
    public string? VendorPublicIp { get; set; }
    public string VendorVersion { get; set; } = "uk-pilot-1";
    public bool IsConfigured => Enabled && !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret)
        && Uri.TryCreate(RedirectUri, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback)
        && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);
}

public sealed record HmrcSandboxToken(string AccessToken, int ExpiresIn);
public sealed record HmrcSandboxReceipt(string? ReceiptId, string FormBundleNumber);
public sealed class HmrcSandboxProviderException(string code, bool ambiguous = false) : Exception("HMRC sandbox request failed: " + code)
{
    public string Code { get; } = code;
    public bool Ambiguous { get; } = ambiguous;
}

public interface IHmrcSandboxClient
{
    Task<HmrcSandboxToken> ExchangeAsync(string code, string verifier, CancellationToken ct);
    Task<IReadOnlyList<HmrcSandboxObligation>> ObligationsAsync(string token, string vrn, DateOnly from, DateOnly to, IReadOnlyDictionary<string,string> headers, CancellationToken ct);
    Task<HmrcSandboxReceipt> SubmitAsync(string token, string vrn, string payload, IReadOnlyDictionary<string,string> headers, CancellationToken ct);
    Task<string> RetrieveAsync(string token, string vrn, string periodKey, IReadOnlyDictionary<string,string> headers, CancellationToken ct);
}

public sealed class HmrcSandboxClient(HttpClient http, IOptions<HmrcSandboxOptions> options) : IHmrcSandboxClient
{
    public const string ApiOrigin = "https://test-api.service.hmrc.gov.uk";
    public const string AuthorizeOrigin = "https://test-www.tax.service.gov.uk/oauth/authorize";
    public async Task<HmrcSandboxToken> ExchangeAsync(string code, string verifier, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Post, "/oauth/token");
        request.Content = new FormUrlEncodedContent(new Dictionary<string,string>
        {
            ["client_id"] = options.Value.ClientId, ["client_secret"] = options.Value.ClientSecret,
            ["grant_type"] = "authorization_code", ["redirect_uri"] = options.Value.RedirectUri,
            ["code"] = code, ["code_verifier"] = verifier
        });
        using var response = await http.SendAsync(request, ct);
        await CheckAsync(response, false, ct);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = json.RootElement;
        if (!root.TryGetProperty("access_token", out var token) || string.IsNullOrWhiteSpace(token.GetString())
            || !root.TryGetProperty("expires_in", out var expires) || !expires.TryGetInt32(out var seconds) || seconds <= 0)
            throw new HmrcSandboxProviderException("invalid_token_response");
        return new(token.GetString()!, Math.Min(seconds, 14400));
    }
    public async Task<IReadOnlyList<HmrcSandboxObligation>> ObligationsAsync(string token, string vrn, DateOnly from, DateOnly to, IReadOnlyDictionary<string,string> headers, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, $"/organisations/vat/{Vrn(vrn)}/obligations?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}", token, headers);
        using var response = await http.SendAsync(request, ct);
        await CheckAsync(response, false, ct);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return json.RootElement.GetProperty("obligations").EnumerateArray().Select(x => new HmrcSandboxObligation(
            x.GetProperty("periodKey").GetString()!, DateOnly.ParseExact(x.GetProperty("start").GetString()!, "yyyy-MM-dd"),
            DateOnly.ParseExact(x.GetProperty("end").GetString()!, "yyyy-MM-dd"), DateOnly.ParseExact(x.GetProperty("due").GetString()!, "yyyy-MM-dd"),
            x.GetProperty("status").GetString()!)).ToArray();
    }
    public async Task<HmrcSandboxReceipt> SubmitAsync(string token, string vrn, string payload, IReadOnlyDictionary<string,string> headers, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Post, $"/organisations/vat/{Vrn(vrn)}/returns", token, headers);
        request.Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, ct);
        await CheckAsync(response, true, ct);
        if (response.StatusCode != HttpStatusCode.Created) throw new HmrcSandboxProviderException("unexpected_submission_response", true);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (!json.RootElement.TryGetProperty("formBundleNumber", out var bundle) || string.IsNullOrWhiteSpace(bundle.GetString()))
            throw new HmrcSandboxProviderException("missing_receipt", true);
        return new(response.Headers.TryGetValues("Receipt-ID", out var ids) ? ids.FirstOrDefault() : null, bundle.GetString()!);
    }
    public async Task<string> RetrieveAsync(string token, string vrn, string periodKey, IReadOnlyDictionary<string,string> headers, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, $"/organisations/vat/{Vrn(vrn)}/returns/{Uri.EscapeDataString(periodKey)}", token, headers);
        using var response = await http.SendAsync(request, ct);
        await CheckAsync(response, false, ct);
        return await response.Content.ReadAsStringAsync(ct);
    }
    private HttpRequestMessage Request(HttpMethod method, string path, string? token = null, IReadOnlyDictionary<string,string>? headers = null)
    {
        if (!options.Value.IsConfigured) throw new VatReturnOperationException("hmrc_sandbox_not_configured", "Configure the HMRC sandbox application before connecting.");
        var request = new HttpRequestMessage(method, ApiOrigin + path);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.hmrc.1.0+json"));
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        foreach (var header in headers ?? new Dictionary<string,string>())
            if (header.Key.StartsWith("Gov-", StringComparison.Ordinal)) request.Headers.Add(header.Key, header.Value);
        return request;
    }
    private static string Vrn(string value) => Regex.IsMatch(value, "^[0-9]{9}$") ? value : throw new ArgumentException("A nine-digit sandbox VAT number is required.");
    private static async Task CheckAsync(HttpResponseMessage response, bool submitting, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        string code = "http_" + (int)response.StatusCode;
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (json.RootElement.TryGetProperty("code", out var c) && Regex.IsMatch(c.GetString() ?? "", "^[A-Za-z0-9_]{1,80}$")) code = c.GetString()!;
        }
        catch (JsonException) { }
        throw new HmrcSandboxProviderException(code, submitting && ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.RequestTimeout || code == "DUPLICATE_SUBMISSION"));
    }
}
