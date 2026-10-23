using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bunit;
using VirtualCompany.Api.Tests;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Shared.Contracts.Companies;
using VirtualCompany.Web.Pages;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class TestCompanyControlsTests
{
    private static readonly Guid Company = Guid.Parse("04040404-0404-0404-0404-040404040404");
    [Fact]
    public async Task Typed_client_preserves_context_parameters_revision_and_offline_failure()
    {
        var handler = new Handler(); using var http = new HttpClient(handler) { BaseAddress = new("https://example.test") };
        var client = new TestCompanyApiClient(http, new CompanyApiTransport(http), false);
        await client.PolicyAsync(Company);
        await client.SavePolicyAsync(Company, new(7, [], ["receiver@example.invalid"], []));
        await client.PopulateAsync(Company, new("stable-key", 73, "small", new(2026, 1, 1), new(2026, 1, 31)));
        Assert.All(handler.Requests, r => { Assert.Equal(Company.ToString(), r.Company); Assert.NotNull(r.Correlation); });
        Assert.Contains("\"expectedRevision\":7", handler.Requests[1].Body);
        Assert.Contains("stable-key", handler.Requests[2].Body);
        await Assert.ThrowsAsync<ArgumentException>(() => client.PolicyAsync(Guid.Empty));
        await Assert.ThrowsAsync<TestCompanyApiException>(() => new TestCompanyApiClient(http, new CompanyApiTransport(http), true).PolicyAsync(Company));
    }
    [Fact]
    public void Owner_sees_actual_failure_waiting_and_scoped_record_links()
    {
        var handler = new Handler(); using var context = Context(handler);
        var cut = context.RenderComponent<TestCompanyControls>();
        cut.WaitForElement("#test-recipients");
        Assert.Contains("No eligible sender", cut.Markup); Assert.Contains("Retry scheduled", cut.Markup);
        Assert.Contains("Waiting for the preceding step", cut.Markup); Assert.Contains("Stored fixture failure", cut.Markup);
        var link = cut.Find("a[href*='/finance/invoices/']"); Assert.Contains($"companyId={Company:D}", link.GetAttribute("href"));
        Assert.Contains("financeSource=operational", link.GetAttribute("href"));
        cut.WaitForElement("#supplier-sender");
        Assert.Contains("Supplier scenarios", cut.Markup);
    }
    [Fact]
    public void Retired_records_keep_provenance_without_linking_to_deleted_or_replacement_business_data()
    {
        var handler = new Handler { Retired = true }; using var context = Context(handler);
        var cut = context.RenderComponent<TestCompanyControls>();
        cut.WaitForAssertion(() => Assert.Contains("Retired by reset; retained for history", cut.Markup));
        Assert.Empty(cut.FindAll("a[href*='/finance/invoices/']"));
    }
    [Fact]
    public void Selected_template_posts_exact_version_and_shows_its_bounded_counts()
    {
        var handler = new Handler(); using var context = Context(handler);
        var cut = context.RenderComponent<TestCompanyControls>();
        cut.WaitForAssertion(() => Assert.False(cut.Find(".test-populate fieldset").HasAttribute("disabled")));
        cut.Find("#test-template").Change("fictional-workshop/1");
        Assert.Equal("3", cut.Find(".test-populate .template-counts dd").TextContent);
        cut.Find(".test-populate form").Submit();
        cut.WaitForAssertion(() => Assert.Contains(handler.Requests, r => r.Path.EndsWith("/populate")));
        var posted = handler.Requests.Single(x => x.Path.EndsWith("/populate"));
        Assert.Equal("fictional-workshop/1",JsonSerializer.Deserialize<PopulateTestCompanyRequest>(posted.Body,new JsonSerializerOptions(JsonSerializerDefaults.Web))!.TemplateVersion);
    }
    [Fact]
    public void Non_owner_never_requests_or_renders_private_controls()
    {
        var handler = new Handler { Owner = false }; using var context = Context(handler);
        var cut = context.RenderComponent<TestCompanyControls>();
        cut.WaitForAssertion(() => Assert.Contains("Active owner access", cut.Markup));
        Assert.Empty(cut.FindAll("form")); Assert.DoesNotContain(handler.Requests, r => r.Path.Contains("test-companies"));
    }
    [Fact]
    public void Backend_permission_loss_clears_private_surface()
    {
        var handler = new Handler { PolicyDenied = true }; using var context = Context(handler);
        var cut = context.RenderComponent<TestCompanyControls>();
        cut.WaitForAssertion(() => Assert.Contains("Active owner access", cut.Markup)); Assert.Empty(cut.FindAll("form"));
    }
    [Fact]
    public void Supplier_uncertain_request_retains_its_key_and_persisted_milestones_are_visible()
    {
        var handler = new Handler { LoseSupplierResponse = true }; using var context = Context(handler);
        var cut = context.RenderComponent<TestCompanySupplierControls>(p => p.Add(x => x.CompanyId, Company).Add(x => x.UserId, Guid.NewGuid()));
        cut.WaitForElement("#supplier-sender");
        cut.Find("#supplier-sender").Change(Handler.Sender.ToString()); cut.Find("#supplier-receiver").Change(Handler.Receiver.ToString());
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains("Retry the same request", cut.Markup, StringComparison.OrdinalIgnoreCase));
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains("Submission uncertain", cut.Markup));
        var attempts = handler.Requests.Where(x => x.Path.EndsWith("supplier-scenarios") && !string.IsNullOrWhiteSpace(x.Body)).ToList();
        Assert.Equal(2, attempts.Count);
        Assert.Equal(attempts[0].Body, attempts[1].Body);
        Assert.Contains("never automatically resends", cut.Markup);
        Assert.DoesNotContain("/finance/bills/", cut.Markup);
    }
    private static TestContext Context(Handler handler)
    {
        var context = new TestContext().AddVirtualCompanyWebPresentationServices(); context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.JSInterop.SetupModule("./js/test-company-controls.js").Mode = JSRuntimeMode.Loose;
        var http = new HttpClient(handler) { BaseAddress = new("https://example.test") };
        context.Services.AddSingleton(new TestCompanyApiClient(http, new CompanyApiTransport(http), false));
        context.Services.AddSingleton(new OnboardingApiClient(http));
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/settings/test-company?companyId={Company:D}");
        return context;
    }
    private sealed class Handler : HttpMessageHandler
    {
        public bool Owner = true, PolicyDenied, LoseSupplierResponse, Retired;
        public static Guid Sender = Guid.Parse("55555555-5555-5555-5555-555555555551"), Receiver = Guid.Parse("55555555-5555-5555-5555-555555555552");
        private TestCompanySupplierBillRunDto? supplierRun;
        public List<(string Path, string? Company, string? Correlation, string Body)> Requests = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add((path, request.Headers.TryGetValues("X-Company-Id", out var companies) ? companies.Single() : null,
                request.Headers.TryGetValues("X-Correlation-Id", out var correlations) ? correlations.Single() : null,
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            if (path.Contains("policy") && PolicyDenied) return new(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new { detail = "Owner access was removed." }) };
            if (path.EndsWith("supplier-scenarios") && request.Method == HttpMethod.Post)
            {
                if (LoseSupplierResponse) { LoseSupplierResponse = false; throw new HttpRequestException("Controlled lost response."); }
                var scenario = JsonSerializer.Deserialize<RunTestCompanySupplierScenarioRequest>(Requests.Last().Body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                var parameters = scenario.Input;
                supplierRun = new(Guid.NewGuid(), Company, parameters, "ambiguous", DateTime.UtcNow, null,
                    [new("bill_01", "ambiguous", 1, "<actual-message@invalid>", null, "submission_reconciliation", null, [])]);
                return new(HttpStatusCode.Accepted) { Content = JsonContent.Create(new TestCompanySupplierScenarioRunDto(supplierRun,new("supplier-normal",1,"hash"),0,"approved_bill",scenario)) };
            }
            object body = path switch
            {
                var p when p.EndsWith("templates") => TestCompanyScenarioFixtures.Templates,
                var p when p.EndsWith("supplier-scenarios/capabilities") => TestCompanyScenarioFixtures.Scenarios,
                var p when p.EndsWith("supplier-scenarios") => Array.Empty<TestCompanySupplierScenarioRunDto>(),
                var p when p.EndsWith("execution") => new TestCompanyExecutionDiagnosticsDto(Company,0,"active",false,[],[]),
                var p when p.EndsWith("fresh-companies") => Array.Empty<FreshTestCompanyOperationDto>(),
                var p when p.EndsWith("customer-invoices/setup") => new TestCompanyCustomerInvoiceSetupDto("SEK", [], [], [], [], [], ["generic-exempt"], []),
                var p when p.EndsWith("customer-invoices") => Array.Empty<TestCompanyCustomerInvoiceRunDto>(),
                "/api/auth/me" => new CurrentUserContextViewModel { User = new() { Id = Guid.NewGuid() }, Memberships = [new() { CompanyId = Company, CompanyName = "Actual test", MembershipRole = Owner ? "owner" : "employee", Status = "active", IsTestCompany = true }], ActiveCompany = new() { CompanyId = Company, IsTestCompany = true } },
                var p when p.EndsWith("profile") => new TestCompanyProfileDto(Company, Guid.NewGuid(), "Actual test", 1, DateTime.UtcNow, true, true, "blocked", "Configure email"),
                var p when p.EndsWith("policy") => new TestCompanyPolicyDto(Company, 7, [], [], [], false, "blocked", "An active owner must configure test routes.", []),
                var p when p.EndsWith("supplier-bills/setup") => new TestCompanySupplierBillSetupDto([new(Sender, "sender@invalid", "sales", true, false), new(Receiver, "receiver@invalid", "finance", false, true)], "Connect controlled mailboxes", "SEK"),
                var p when p.EndsWith("supplier-bills") => supplierRun is null ? Array.Empty<TestCompanySupplierBillRunDto>() : new[] { supplierRun },
                var p when p.EndsWith("runs") => new[] { Run() },
                _ => Run()
            };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(body, options: new JsonSerializerOptions(JsonSerializerDefaults.Web)) };
        }
        private TestCompanyRunDto Run() => new(Guid.NewGuid(), Company, "population", "fictional-services/1", "SEK",
            new("key", 73, "small", new(2026, 1, 1), new(2026, 1, 31)), Guid.NewGuid(), "correlation", "retry_scheduled", DateTime.UtcNow, null,
            ["Accounting review required"], [new("finance_setup", 0, "retry_scheduled", 1, DateTime.UtcNow, null, "failure", "Stored fixture failure", "outbox_retry", [new("finance_invoice", Guid.NewGuid(), "historical_fixture") { Available = !Retired, RetiredByResetId = Retired ? Guid.NewGuid() : null }]),
            new("history", 1, "queued", 0, null, null, null, null, "previous_step", [])]);
    }
}
