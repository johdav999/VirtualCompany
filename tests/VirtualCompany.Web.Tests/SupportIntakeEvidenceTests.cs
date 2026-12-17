using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Shared.Contracts.Support;
using VirtualCompany.Web.Components.Support;
using VirtualCompany.Web.Services;
using Xunit;

namespace VirtualCompany.Web.Tests;

public sealed class SupportIntakeEvidenceTests
{
    [Fact]
    public void Sender_review_links_to_the_reference_and_confirmation_refreshes_the_actual_case()
    {
        var company = Guid.NewGuid();
        var ticket = Guid.NewGuid();
        var claimed = Guid.NewGuid();
        var message = Guid.NewGuid();
        var file = Guid.NewGuid();
        var confirmed = false;
        using var c = new TestContext().AddVirtualCompanyWebPresentationServices();
        c.Services.AddSingleton(new SupportApiClient(new HttpClient(new Handler(r =>
        {
            Assert.Equal(company.ToString(), r.Headers.GetValues("X-Company-Id").Single());
            if (r.Method == HttpMethod.Post)
            {
                Assert.EndsWith($"/cases/{ticket}/messages/{message}/confirm-separate", r.RequestUri!.AbsolutePath);
                confirmed = true;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(true) };
            }
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new SupportIntakeCaseEvidence(
                [new(file, "invoice.pdf", 1024)], confirmed ? [] : [new(message, ticket, "SUP-1", "sender@example.test", claimed)])) };
        })) { BaseAddress = new("http://localhost/") }));
        var panel = c.RenderComponent<SupportIntakeEvidence>(p => p.Add(x => x.CompanyId, company).Add(x => x.CaseId, ticket));
        panel.WaitForAssertion(() => Assert.Contains("invoice.pdf", panel.Markup));
        Assert.Contains(claimed.ToString(), panel.Find("a").GetAttribute("href"));
        panel.FindAll("button").Single(b => b.TextContent == "Keep as a separate case").Click();
        panel.WaitForAssertion(() => Assert.DoesNotContain("sender@example.test", panel.Markup));
        Assert.True(confirmed);
        Assert.Equal("Download invoice.pdf", panel.Find("button").GetAttribute("aria-label"));
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> run) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(run(request));
    }
}
