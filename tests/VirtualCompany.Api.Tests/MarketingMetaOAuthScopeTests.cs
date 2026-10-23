using System.Net;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Security;
using VirtualCompany.Infrastructure.Sales;

namespace VirtualCompany.Api.Tests;

public sealed class MarketingMetaOAuthScopeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Facebook_only_login_and_discovery_do_not_require_Instagram(bool includeInstagram)
    {
        var options = new MarketingChannelOAuthOptions();
        options.Meta.IncludeInstagram = includeInstagram;
        var http = new HttpFixture();
        var adapter = new MetaMarketingOAuthAdapter(http, new Secrets(), Options.Create(new MarketingChannelDeliveryOptions()), Options.Create(options));
        var uri = Uri.UnescapeDataString(adapter.BuildAuthorizationUri(options.Meta, "https://localhost:7120/callback", "state", "challenge").ToString());
        Assert.Contains("pages_manage_posts", uri);
        Assert.Equal(includeInstagram, uri.Contains("instagram_content_publish"));
        var destinations = await adapter.DiscoverAsync("fixture-token", CancellationToken.None);
        Assert.Single(destinations);
        Assert.Equal(includeInstagram, http.RequestUri!.Contains("instagram_business_account"));
        Assert.DoesNotContain("fixture-token", http.RequestUri);
    }

    private sealed class HttpFixture : HttpMessageHandler, IHttpClientFactory
    {
        public string? RequestUri;
        public HttpClient CreateClient(string name) => new(this, false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            RequestUri = request.RequestUri!.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"data\":[{\"id\":\"123\",\"name\":\"Test Page\",\"tasks\":[\"CREATE_CONTENT\"],\"access_token\":\"fixture-page-token\"}]}") });
        }
    }
    private sealed class Secrets : IPlatformSecretStore
    {
        public string BackendName => "fixture";
        public bool SupportsWrites => false;
        public Task<PlatformSecretValue?> GetAsync(string name, string? version, CancellationToken ct) => throw new NotSupportedException();
        public Task<PlatformSecretWriteResult> SetAsync(string name, string value, CancellationToken ct) => throw new NotSupportedException();
    }
}
