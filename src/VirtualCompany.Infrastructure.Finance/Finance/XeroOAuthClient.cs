using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class XeroOAuthClient(HttpClient http)
{
    internal static Uri AuthorizationUri(FinanceIntegrationRuntimeSettings settings, string state) =>
        new(QueryHelpers.AddQueryString("https://login.xero.com/identity/connect/authorize",
            new Dictionary<string, string?>
            {
                ["response_type"] = "code", ["client_id"] = settings.ClientId,
                ["redirect_uri"] = settings.RedirectUri, ["scope"] = string.Join(' ', settings.Scopes), ["state"] = state
            }));

    internal Task<XeroTokens> ExchangeAsync(FinanceIntegrationRuntimeSettings settings, string code, CancellationToken ct) =>
        RequestTokensAsync(settings, new() { ["grant_type"] = "authorization_code", ["code"] = code,
            ["redirect_uri"] = settings.RedirectUri }, ct);

    internal Task<XeroTokens> RefreshAsync(FinanceIntegrationRuntimeSettings settings, string refreshToken, CancellationToken ct) =>
        RequestTokensAsync(settings, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken }, ct);

    private async Task<XeroTokens> RequestTokensAsync(FinanceIntegrationRuntimeSettings settings,
        Dictionary<string, string> form, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://identity.xero.com/connect/token")
        {
            Content = new FormUrlEncodedContent(form)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.ClientId}:{settings.ClientSecret}")));
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            using var error = await ReadJsonAsync(response, ct);
            if (Text(error.RootElement, "error") == "invalid_grant")
                throw new XeroConnectionException("Xero authorisation has expired. Reconnect Xero.",
                    "Xero-behörigheten har upphört. Anslut Xero igen.", reconnect: true);
        }
        if (!response.IsSuccessStatusCode) throw ProviderFailure();
        using var json = await ReadJsonAsync(response, ct);
        var root = json.RootElement;
        if (!string.Equals(Text(root, "token_type"), "Bearer", StringComparison.OrdinalIgnoreCase) ||
            Text(root, "access_token") is not { Length: > 0 } access ||
            Text(root, "refresh_token") is not { Length: > 0 } refresh ||
            !root.TryGetProperty("expires_in", out var seconds) || seconds.ValueKind != JsonValueKind.Number ||
            !seconds.TryGetInt32(out var expiry) || expiry is <= 0 or > 1800)
            throw ProviderFailure();
        var scopes = Text(root, "scope")?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (scopes is null)
        {
            using var claims = ReadAccessClaims(access);
            if (!claims.RootElement.TryGetProperty("scope", out var values) || values.ValueKind != JsonValueKind.Array)
                throw ProviderFailure();
            scopes = values.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray();
        }
        return new(access, refresh, TimeSpan.FromSeconds(expiry), scopes);
    }

    internal async Task<XeroOrganisation> ReadOrganisationAsync(XeroTokens tokens, CancellationToken ct)
    {
        // This access token came directly from Xero's token endpoint. The event claim is only
        // a filter; Xero authenticates the token and enforces the connection on both reads.
        using var claims = ReadAccessClaims(tokens.AccessToken);
        if (!Guid.TryParse(Text(claims.RootElement, "authentication_event_id"), out var eventId) || eventId == Guid.Empty)
            throw ProviderFailure();
        using var connections = await GetAsync($"https://api.xero.com/connections?authEventId={eventId:D}", tokens.AccessToken, null, ct);
        if (connections.RootElement.ValueKind != JsonValueKind.Array || connections.RootElement.GetArrayLength() != 1)
            throw new XeroConnectionException("Select exactly one Xero organisation and connect again.",
                "Välj exakt en Xero-organisation och anslut igen.");
        var connection = connections.RootElement[0];
        if (!string.Equals(Text(connection, "tenantType"), "ORGANISATION", StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParse(Text(connection, "authEventId"), out var returnedEvent) || returnedEvent != eventId ||
            !Guid.TryParse(Text(connection, "tenantId"), out var tenantId) || tenantId == Guid.Empty)
            throw ProviderFailure();

        using var details = await GetAsync("https://api.xero.com/api.xro/2.0/Organisation", tokens.AccessToken, tenantId, ct);
        if (!details.RootElement.TryGetProperty("Organisations", out var organisations) ||
            organisations.ValueKind != JsonValueKind.Array || organisations.GetArrayLength() != 1)
            throw ProviderFailure();
        var org = organisations[0];
        if (Text(org, "OrganisationID") is { } id && (!Guid.TryParse(id, out var organisationId) || organisationId != tenantId))
            throw ProviderFailure();
        if (Text(org, "CountryCode") != "GB" || Text(org, "BaseCurrency") != "GBP")
            throw new XeroConnectionException("Connect a UK Xero organisation with GBP as its base currency.",
                "Anslut en brittisk Xero-organisation med GBP som basvaluta.");
        return new(tenantId, Text(org, "Name"));
    }

    private async Task<JsonDocument> GetAsync(string url, string access, Guid? tenantId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (tenantId.HasValue) request.Headers.Add("xero-tenant-id", tenantId.Value.ToString("D"));
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw ProviderFailure();
        return await ReadJsonAsync(response, ct);
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var stream = await response.Content.ReadAsStreamAsync(ct);
            return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        }
        catch (JsonException) { throw ProviderFailure(); }
    }

    private static string? Text(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var item) &&
        item.ValueKind == JsonValueKind.String ? item.GetString() : null;

    private static JsonDocument ReadAccessClaims(string accessToken)
    {
        var parts = accessToken.Split('.');
        if (parts.Length != 3) throw ProviderFailure();
        try { return JsonDocument.Parse(WebEncoders.Base64UrlDecode(parts[1])); }
        catch (Exception ex) when (ex is FormatException or JsonException) { throw ProviderFailure(); }
    }

    private static XeroConnectionException ProviderFailure() => new(
        "Xero could not verify the connection. Check the application settings and try again.",
        "Xero kunde inte verifiera anslutningen. Kontrollera programinställningarna och försök igen.");
}

internal sealed record XeroOrganisation(Guid TenantId, string? Name);
internal sealed record XeroTokens(string AccessToken, string RefreshToken, TimeSpan Lifetime, string[] Scopes)
{
    public override string ToString() => nameof(XeroTokens);
}
