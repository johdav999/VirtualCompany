using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VirtualCompany.Infrastructure.Finance;

internal sealed class SpirisAuthorizationClient(IHttpClientFactory factory)
{
    private const string Identity = "https://identity.vismaonline.com/connect/";

    internal static Uri Authorize(FinanceIntegrationRuntimeSettings settings, string state)
    {
        var fields = new Dictionary<string, string>
        {
            ["client_id"] = settings.ClientId, ["redirect_uri"] = settings.RedirectUri, ["state"] = state,
            ["scope"] = string.Join(" ", settings.Scopes), ["response_type"] = "code", ["prompt"] = "select_account",
            ["acr_values"] = "service:44643EB1-3F76-4C1C-A672-402AE8085934"
        };
        return new Uri(Identity + "authorize?" + string.Join("&", fields.Select(x => x.Key + "=" + Uri.EscapeDataString(x.Value))));
    }

    public async Task<SpirisTokens> ExchangeAsync(FinanceIntegrationRuntimeSettings settings, string value,
        bool refresh, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Identity + "token");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.ClientId + ":" + settings.ClientSecret)));
        var fields = new Dictionary<string, string> { ["grant_type"] = refresh ? "refresh_token" : "authorization_code" };
        if (refresh) fields.Add("refresh_token", value);
        else
        {
            fields.Add("code", value);
            fields.Add("redirect_uri", settings.RedirectUri);
        }
        request.Content = new FormUrlEncodedContent(fields);
        using var client = factory.CreateClient(SpirisOAuthService.ClientName);
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                var error = await ReadAsync<SpirisTokenError>(response, ct);
                if (error?.Error == "invalid_grant")
                    throw new SpirisInvalidGrantException();
            }
            throw new HttpRequestException("Spiris token service returned an unsuccessful response.", null, response.StatusCode);
        }
        var result = await ReadAsync<SpirisTokens>(response, ct);
        if (result is null || string.IsNullOrWhiteSpace(result.AccessToken) || result.ExpiresIn is <= 0 or > 604800
            || (!refresh && string.IsNullOrWhiteSpace(result.RefreshToken))
            || !string.Equals(result.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Spiris returned an incomplete token response.");
        if (result.Scope is { } granted && !SpirisFinanceIntegrationApplicationDefinition.ReadScopes
            .All(scope => granted.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(scope, StringComparer.Ordinal)))
            throw new SpirisInvalidGrantException();
        return result;
    }

    public async Task<SpirisCompany> IdentifyAsync(string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, SpirisOAuthService.ApiBaseUrl + "companysettings");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var client = factory.CreateClient(SpirisOAuthService.ClientName);
        using var response = await client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var company = await ReadAsync<SpirisCompany>(response, ct);
        if (company is null || string.IsNullOrWhiteSpace(company.CompanyIdentifier) ||
            !string.Equals(company.CountryCode, "SE", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Select a Swedish Spiris company.");
        return company;
    }

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try { return await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct); }
        catch (JsonException) { throw new InvalidOperationException("Spiris returned an unreadable response."); }
    }

    internal sealed record SpirisCompany(string CompanyIdentifier, string CountryCode, string Name, string? CorporateIdentityNumber);
    internal sealed record SpirisTokens(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("token_type")] string TokenType,
        [property: JsonPropertyName("expires_in")] int ExpiresIn, string? Scope);
    private sealed record SpirisTokenError(string? Error);
}

internal sealed class SpirisInvalidGrantException() : InvalidOperationException("Spiris authorization has expired or its permissions changed.");
