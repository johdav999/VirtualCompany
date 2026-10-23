using System.Net;
using System.Net.Http.Json;
using VirtualCompany.Application.Marketing;

namespace VirtualCompany.Api.Tests;

public sealed partial class MarketingVideoProductionTests
{
    [Fact]
    public async Task Submitting_content_without_variants_returns_conflict_not_server_error()
    {
        await Seed(); using var c = Client();
        var response = await c.PostAsJsonAsync($"api/marketing/content/{brief}/submit", new { });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("Content preflight found issues", await response.Content.ReadAsStringAsync());
        var preflight = await c.GetAsync($"api/marketing/content/{brief}/preflight");
        Assert.Equal(HttpStatusCode.OK, preflight.StatusCode);
        Assert.Contains("Add at least one content variant", await preflight.Content.ReadAsStringAsync());
    }
    [Fact]
    public async Task Content_purpose_limit_returns_actionable_validation_and_allows_correction()
    {
        await Seed(); using var c = Client();
        var request = new CreateMarketingContentBriefRequest(null, null, "Test", new string('a', 2001), "Readers", "social", "en", "Clear", "Learn more", null);
        var rejected = await c.PostAsJsonAsync("api/marketing/content", request);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("purpose must be 2000 characters or fewer", await rejected.Content.ReadAsStringAsync());
        var accepted = await c.PostAsJsonAsync("api/marketing/content", request with { Purpose = new string('a', 2000) });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }
}
