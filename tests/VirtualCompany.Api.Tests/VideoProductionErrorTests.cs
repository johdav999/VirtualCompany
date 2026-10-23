using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Options;
using VirtualCompany.Infrastructure.Sales;

namespace VirtualCompany.Api.Tests;

public sealed class VideoProductionErrorTests
{
    [Fact]
    public async Task Retained_error_message_is_parsed_and_bounded_for_storage()
    {
        var id = Guid.NewGuid();
        using var http = new HttpClient(new ErrorHandler(id));
        var client = new VideoProductionClient(http, Options.Create(new MarketingVideoOptions()));
        var result = await client.GetAsync(id, default);
        Assert.Equal("AI_NARRATION_TIMING_CONFLICT", result.FailureCode);
        Assert.StartsWith("Voice-over takes 24.9 seconds.", result.FailureSummary);
        Assert.Equal(1000, result.FailureSummary!.Length);
    }
    private sealed class ErrorHandler(Guid id) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                id, state = "failed", progress = new { percent = 10 },
                error = new { code = "AI_NARRATION_TIMING_CONFLICT", message = "Voice-over takes 24.9 seconds." + new string('x', 2100) }
            }) });
        }
    }
}
