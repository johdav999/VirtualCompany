using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Security;
using VirtualCompany.Infrastructure.Sales;
namespace VirtualCompany.Api.Tests;
public sealed class MarketingFacebookVideoPublisherTests
{
    private sealed class Secrets : IPlatformSecretStore
    {
        public string BackendName => "fixture"; public bool SupportsWrites => false;
        public Task<PlatformSecretValue?> GetAsync(string name,string? version,CancellationToken ct) => Task.FromResult<PlatformSecretValue?>(new("fixture-token", "1", DateTime.UtcNow));
        public Task<PlatformSecretWriteResult> SetAsync(string n,string v,CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class HttpFixture(HttpStatusCode status, string json) : HttpMessageHandler, IHttpClientFactory
    {
        public string? Uri, Body; public AuthenticationHeaderValue? Authorization;
        public HttpClient CreateClient(string name) => new(this, false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)
        { Uri=r.RequestUri!.ToString(); Body=r.Content is null ? null : await r.Content.ReadAsStringAsync(ct); Authorization=r.Headers.Authorization; return new(status){ Content=new StringContent(json) }; }
    }
    [Theory]
    [InlineData(200, "{\"id\":\"123\"}", "succeeded")]
    [InlineData(200, "{}", "ambiguous")]
    [InlineData(200, "not-json", "ambiguous")]
    [InlineData(429, "{}", "retryable")]
    [InlineData(503, "{}", "ambiguous")]
    [InlineData(403, "{}", "failed")]
    public async Task Upload_sends_binary_multipart_and_classifies_unknown_writes_conservatively(int status,string body,string expected)
    {
        var http = new HttpFixture((HttpStatusCode)status,body);
        var publisher = new MetaMarketingChannelPublisher(http,new Secrets(),Options.Create(new MarketingChannelDeliveryOptions()));
        var result = await publisher.PublishVideoAsync("123", "A caption", [1,2,3], "fixture", CancellationToken.None);
        Assert.Equal(expected,result.Outcome); Assert.Equal("https://graph-video.facebook.com/v24.0/123/videos",http.Uri);
        Assert.Contains("name=source",http.Body); Assert.Contains("video/mp4",http.Body); Assert.Contains("A caption",http.Body);
        Assert.Equal("Bearer",http.Authorization!.Scheme); Assert.DoesNotContain("fixture-token",http.Uri);
    }
    [Theory]
    [InlineData("{\"status\":{\"video_status\":\"ready\"},\"published\":true}","succeeded")]
    [InlineData("{\"status\":{\"video_status\":\"processing\"},\"published\":true}","ambiguous")]
    [InlineData("{\"status\":{\"video_status\":\"ready\"},\"published\":false}","ambiguous")]
    [InlineData("{}","ambiguous")]
    public async Task Verification_requires_both_ready_and_published(string json,string expected)
    {
        var http=new HttpFixture(HttpStatusCode.OK,json);
        var result=await MarketingFacebookVideoReconciliation.ReadAsync(http.CreateClient("fixture"),"v24.0","123","fixture",CancellationToken.None);
        Assert.Equal(expected,result.Outcome);
    }
}
