using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Shared.Contracts.Companies;
using VirtualCompany.Web.Pages;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class TestCompanyPopulationContextRecoveryTests
{
    private static readonly Guid Company = Guid.NewGuid(), OtherCompany = Guid.NewGuid(), Actor = Guid.NewGuid();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Company_change_unlocks_population_and_late_completion_cannot_unlock_another_request()
    {
        var handler = new Handler();
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var module = context.JSInterop.SetupModule("./js/test-company-controls.js"); module.Mode = JSRuntimeMode.Loose;
        using var http = new HttpClient(handler) { BaseAddress = new("https://example.test") };
        context.Services.AddSingleton(new TestCompanyApiClient(http, new CompanyApiTransport(http), false));
        context.Services.AddSingleton(new OnboardingApiClient(http));
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo($"/settings/test-company?companyId={Company:D}");
        var cut = context.RenderComponent<TestCompanyControls>();
        Ready(cut);
        cut.Find("#test-template").Change("fictional-workshop/1");
        var originalSubmission = cut.Find(".test-populate form").TriggerEventAsync("onsubmit", EventArgs.Empty);
        Task? otherSubmission = null;
        try
        {
            cut.WaitForAssertion(() => Assert.Single(handler.Posts));
            var original = JsonSerializer.Deserialize<PopulateTestCompanyRequest>(handler.Posts[0].Body, Json)!;
            module.Setup<PopulateTestCompanyRequest?>("read", call => Equals(call.Arguments[1], Company) && Equals(call.Arguments[2], "population")).SetResult(original);

            await cut.InvokeAsync(() => navigation.NavigateTo($"/settings/test-company?companyId={OtherCompany:D}"));
            Ready(cut);
            otherSubmission = cut.Find(".test-populate form").TriggerEventAsync("onsubmit", EventArgs.Empty);
            cut.WaitForAssertion(() => Assert.Equal(2, handler.Posts.Count));

            handler.FirstResponse.TrySetResult(); await originalSubmission;
            cut.WaitForAssertion(() => Assert.True(cut.Find(".test-populate button[type=submit]").HasAttribute("disabled")));
            Assert.Contains("Requesting population", cut.Find(".test-populate [role=status]").TextContent);
            Assert.DoesNotContain(module.Invocations["clear"], call => Equals(call.Arguments[1], Company));

            handler.SecondResponse.TrySetResult(); await otherSubmission;
            cut.WaitForAssertion(() => Assert.Contains("Population is recorded", cut.Find(".test-populate [role=status]").TextContent));
            await cut.InvokeAsync(() => navigation.NavigateTo($"/settings/test-company?companyId={Company:D}"));
            cut.WaitForAssertion(() => Assert.Contains("Retry the same request", cut.Find(".test-populate button[type=submit]").TextContent));
            cut.Find(".test-populate form").Submit();
            cut.WaitForAssertion(() => Assert.Equal(3, handler.Posts.Count));
            Assert.Equal(handler.Posts[0], handler.Posts[2]);
            Assert.Equal(OtherCompany, handler.Posts[1].Company);
        }
        finally
        {
            handler.FirstResponse.TrySetResult(); handler.SecondResponse.TrySetResult();
            await originalSubmission; if (otherSubmission is not null) await otherSubmission;
        }
    }

    private static void Ready(IRenderedComponent<TestCompanyControls> cut) => cut.WaitForAssertion(() =>
        Assert.False(cut.Find(".test-populate button[type=submit]").HasAttribute("disabled")));

    private sealed class Handler : HttpMessageHandler
    {
        private Guid activeCompany = Company;
        public List<(Guid Company, string Body)> Posts = [];
        public TaskCompletionSource FirstResponse = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondResponse = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var company = request.Headers.TryGetValues("X-Company-Id", out var values) ? Guid.Parse(values.Single()) : Company;
            object result;
            if (path == "/api/auth/select-company")
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                activeCompany = body.RootElement.GetProperty("companyId").GetGuid();
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new CompanySelectionViewModel { CompanyId = activeCompany }) };
            }
            if (request.Method == HttpMethod.Post && path.EndsWith("/populate"))
            {
                var raw = await request.Content!.ReadAsStringAsync(ct); Posts.Add((company, raw));
                // A response can arrive after cancellation, including work already accepted by the server.
                if (Posts.Count == 1) await FirstResponse.Task;
                else if (Posts.Count == 2) await SecondResponse.Task;
                var p = JsonSerializer.Deserialize<PopulateTestCompanyRequest>(raw, Json)!;
                result = new TestCompanyRunDto(Guid.NewGuid(), company, "population", p.TemplateVersion, "SEK", p, Actor,
                    "correlation", "queued", DateTime.UtcNow, null, [], []);
            }
            else result = path switch
            {
                "/api/auth/me" => new CurrentUserContextViewModel { User = new() { Id = Actor }, ActiveCompany = new() { CompanyId = activeCompany, IsTestCompany = true }, Memberships =
                    [new() { CompanyId = Company, MembershipRole = "owner", Status = "active", IsTestCompany = true },
                     new() { CompanyId = OtherCompany, MembershipRole = "owner", Status = "active", IsTestCompany = true }] },
                var p when p.EndsWith("/profile") => new TestCompanyProfileDto(company, Actor, "Current company", 1, DateTime.UtcNow, true, true, "blocked", "Setup required"),
                var p when p.EndsWith("/policy") => new TestCompanyPolicyDto(company, 1, [], [], [], false, "blocked", "Setup required", []),
                var p when p.EndsWith("/templates") => TestCompanyScenarioFixtures.Templates,
                var p when p.EndsWith("/runs") => Array.Empty<TestCompanyRunDto>(),
                var p when p.EndsWith("/supplier-bills/setup") => new TestCompanySupplierBillSetupDto([], "Setup required", "SEK"),
                var p when p.EndsWith("/supplier-bills") => Array.Empty<TestCompanySupplierBillRunDto>(),
                var p when p.EndsWith("/capabilities") => TestCompanyScenarioFixtures.Scenarios,
                var p when p.EndsWith("/supplier-scenarios") => Array.Empty<TestCompanySupplierScenarioRunDto>(),
                var p when p.EndsWith("/execution") => new TestCompanyExecutionDiagnosticsDto(company, 0, "active", false, [], []),
                var p when p.EndsWith("/fresh-companies") => Array.Empty<FreshTestCompanyOperationDto>(),
                var p when p.EndsWith("/customer-invoices/setup") => new TestCompanyCustomerInvoiceSetupDto("SEK", [], [], [], [], [], ["generic-exempt"], []),
                var p when p.EndsWith("/customer-invoices") => Array.Empty<TestCompanyCustomerInvoiceRunDto>(),
                _ => throw new InvalidOperationException("Unexpected route: " + path)
            };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(result) };
        }
    }
}
