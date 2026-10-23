using System.Net;
using System.Text.Json;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class MarketingOAuthCallbackTests
{
    [Theory]
    [InlineData(null, "https://web.example/api/marketing/channel-oauth/callback")]
    [InlineData("https://localhost:7120/api/marketing/channel-oauth/callback", "https://localhost:7120/api/marketing/channel-oauth/callback")]
    public async Task Start_preserves_company_and_uses_configured_public_callback(string? configured, string expected)
    {
        var transport = new Transport();
        var company = Guid.NewGuid();
        var client = new MarketingApiClient(transport, false, configured);
        await client.StartChannelOAuthAsync(company, "meta", "https://web.example/api/marketing/channel-oauth/callback");
        Assert.Equal(company, transport.Company);
        using var body = JsonDocument.Parse(transport.Body!);
        Assert.Equal(expected, body.RootElement.GetProperty("redirectUri").GetString());
        Assert.Equal("meta", body.RootElement.GetProperty("provider").GetString());
    }

    private sealed class Transport : ICompanyApiTransport
    {
        public Uri? BaseAddress => new("http://internal-api/");
        public Guid Company;
        public string? Body;
        public async Task<HttpResponseMessage> SendAsync(Guid companyId, HttpMethod method, string uri, HttpContent? content, CancellationToken ct)
        {
            Company = companyId;
            Body = await content!.ReadAsStringAsync(ct);
            return new(HttpStatusCode.OK) { Content = new StringContent("{\"provider\":\"meta\",\"authorizationUri\":\"https://www.facebook.com/dialog/oauth\",\"expiresUtc\":\"2026-10-22T12:00:00Z\"}") };
        }
    }
}
