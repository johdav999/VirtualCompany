using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Shared.Contracts.Documents;
using VirtualCompany.Web.Components;
using VirtualCompany.Web.Pages;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Api.Tests;

public sealed class DocumentOnboardingPanelTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Completed_company_guide_offers_a_single_bulk_action_above_the_workshop(bool hasIndexedDocuments)
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var company = Guid.NewGuid();
        var documentHandler = new Handler(Guid.NewGuid(), hasIndexedDocuments);
        using var onboardingHttp = new HttpClient(new CompletedWorkspaceHandler(company)) { BaseAddress = new("http://localhost/") };
        using var documentHttp = new HttpClient(documentHandler) { BaseAddress = new("http://localhost/") };
        context.Services.AddSingleton(new OnboardingApiClient(onboardingHttp));
        context.Services.AddSingleton(new CompanyDocumentApiClient(new CompanyApiTransport(documentHttp), false));
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/onboarding?companyId={company:D}");

        var page = context.RenderComponent<Onboarding>();

        var card = page.WaitForElement("[data-testid='onboarding-completed-documents']");
        var button = card.QuerySelector("button.btn-primary")!;
        Assert.Equal("Onboard company documents", button.TextContent.Trim());
        Assert.Equal($"/settings/document-repositories?companyId={company:D}", card.QuerySelector("a")!.GetAttribute("href"));
        Assert.Single(page.FindComponents<DocumentOnboardingPanel>());
        Assert.True(page.Markup.IndexOf("onboarding-completed-documents", StringComparison.Ordinal) <
                    page.Markup.IndexOf("onboarding-layout", StringComparison.Ordinal));
        Assert.Null(documentHandler.Method);

        button.Click();

        var expected = hasIndexedDocuments ? "Example buyer" : "No indexed documents are available yet.";
        page.WaitForAssertion(() => Assert.Contains(expected, page.Find("[data-testid='onboarding-completed-documents']").TextContent));
        Assert.Equal(HttpMethod.Post, documentHandler.Method);
        Assert.Equal($"/api/companies/{company:D}/document-onboarding", documentHandler.Path);
    }

    [Fact]
    public void Onboard_displays_source_links_and_clears_previous_company_on_switch()
    {
        using var context = new TestContext();
        context.AddVirtualCompanyWebPresentationServices();
        var company = Guid.NewGuid();
        var document = Guid.NewGuid();
        var handler = new Handler(document) { IncludeMarketing = true };
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(new CompanyDocumentApiClient(new CompanyApiTransport(http), false));
        var page = context.RenderComponent<DocumentOnboardingPanel>(p => p.Add(x => x.CompanyId, company));
        page.Find("button.btn-primary").Click();
        page.WaitForAssertion(() => Assert.Contains("Example buyer", page.Markup));
        Assert.Contains($"/finance/counterparties?companyId={company:D}", page.Markup);
        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal($"/api/companies/{company:D}/document-onboarding", handler.Path);
        Assert.Contains($"/company-documents/{document:D}?companyId={company:D}", page.Markup);
        Assert.Equal(["Indexed documents", "Batches in progress", "Failed batches"],
            page.FindAll("dl dt").Select(label => label.TextContent));
        Assert.Equal(["1", "0", "0"], page.FindAll("dl dd").Select(value => value.TextContent));
        Assert.All(page.FindAll("svg"), icon => Assert.Equal("true", icon.GetAttribute("aria-hidden")));
        var source = page.Find("a.document-import__source");
        Assert.Contains("Source: Handbook", source.TextContent);
        Assert.Equal($"/company-documents/{document:D}?companyId={company:D}", source.GetAttribute("href"));
        Assert.Equal($"/marketing?companyId={company:D}&section=Strategy&strategyId={document:D}",
            page.FindAll("a").Single(x => x.TextContent == "Marketing direction").GetAttribute("href"));
        Assert.Equal($"/marketing?companyId={company:D}&section=Segments&segmentVersionId={document:D}#segment-{document:N}",
            page.FindAll("a").Single(x => x.TextContent == "Independent cafés").GetAttribute("href"));

        handler.Fail = true;
        page.Find("button.btn-outline-secondary").Click();
        page.WaitForAssertion(() => Assert.Contains("Could not load document onboarding", page.Find("[role='alert']").TextContent));
        Assert.Contains("Example buyer", page.Markup);
        handler.Fail = false;

        var second = Guid.NewGuid();
        page.SetParametersAndRender(p => p.Add(x => x.CompanyId, second).Add(x => x.Section, "finance"));
        Assert.DoesNotContain("Example buyer", page.Markup);
        Assert.Empty(page.FindAll("dl.document-import__metrics"));
        Assert.Empty(page.FindAll("button.btn-primary"));
        page.Find("button").Click();
        page.WaitForAssertion(() => Assert.Equal(HttpMethod.Get, handler.Method));
        Assert.Equal($"/api/companies/{second:D}/document-onboarding?section=finance", handler.Path);
    }

    private sealed class Handler(Guid document, bool hasIndexedDocuments = true) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public string? Path { get; private set; }
        public bool IncludeMarketing { get; init; }
        public bool Fail { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Method = request.Method;
            Path = request.RequestUri!.PathAndQuery;
            if (Fail) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            List<OnboardingDestination> records = hasIndexedDocuments ? [new("finance", "customer", document, "Example buyer", document, "Handbook")] : [];
            if (IncludeMarketing && !Path.Contains("?section=finance", StringComparison.Ordinal))
            {
                records.Add(new("marketing", "marketing_strategy", document, "Marketing direction", document, "Handbook"));
                records.Add(new("marketing", "marketing_segment", document, "Independent cafés", document, "Handbook"));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = JsonContent.Create(new DocumentOnboardingReport(hasIndexedDocuments ? 1 : 0, 0, 0, 0, true, [], records))
            });
        }
    }

    private sealed class CompletedWorkspaceHandler(Guid company) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            object payload = request.RequestUri!.PathAndQuery switch
            {
                "/api/auth/me" => new CurrentUserContextViewModel
                {
                    ActiveCompany = new() { CompanyId = company, CompanyName = "Example company" },
                    Memberships = [new() { CompanyId = company, MembershipRole = "owner", Status = "active" }]
                },
                "/api/onboarding/templates" => Array.Empty<object>(),
                var path when path == $"/api/onboarding/progress?companyId={company:D}" => new OnboardingProgressViewModel
                {
                    CompanyId = company, Name = "Example company", Status = "completed", IsCompleted = true, CurrentStep = 3
                },
                _ => throw new InvalidOperationException($"Unexpected onboarding request {request.RequestUri.PathAndQuery}")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(payload) });
        }
    }
}

