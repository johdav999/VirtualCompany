using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Shared.Contracts.Companies;
using VirtualCompany.Web.Pages;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class TestCompanyContextRecoveryTests
{
    private static readonly Guid Company = Guid.NewGuid(), OtherCompany = Guid.NewGuid(), Actor = Guid.NewGuid();
    private static readonly Guid Sender = Guid.NewGuid(), Receiver = Guid.NewGuid();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Supplier_company_change_cancels_wait_without_losing_original_request_or_disabling_next_scope()
    {
        var handler = new Handler(); using var context = Context(handler);
        var module = context.JSInterop.SetupModule("./js/test-company-controls.js"); module.Mode = JSRuntimeMode.Loose;
        var cut = context.RenderComponent<TestCompanySupplierControls>(p => p.Add(x => x.CompanyId, Company).Add(x => x.UserId, Actor));
        cut.WaitForAssertion(() => Assert.False(cut.Find("fieldset").HasAttribute("disabled")));
        cut.Find("#supplier-sender").Change(Sender.ToString()); cut.Find("#supplier-receiver").Change(Receiver.ToString());
        cut.Find("#supplier-scenario").Change("duplicate"); cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Single(handler.Posts));
        var original = JsonSerializer.Deserialize<RunTestCompanySupplierScenarioRequest>(handler.Posts[0].Body, Json)!;
        module.Setup<RunTestCompanySupplierScenarioRequest?>("read", args => Equals(args.Arguments[1], Company) && Equals(args.Arguments[2], "supplier-scenario")).SetResult(original);

        cut.SetParametersAndRender(p => p.Add(x => x.CompanyId, OtherCompany));
        cut.WaitForAssertion(() => Assert.False(cut.Find("fieldset").HasAttribute("disabled")));
        Assert.DoesNotContain(module.Invocations["clear"], call => Equals(call.Arguments[1], Company));
        cut.SetParametersAndRender(p => p.Add(x => x.CompanyId, Company));
        cut.WaitForAssertion(() => { Assert.True(cut.Find("fieldset").HasAttribute("disabled")); Assert.False(cut.Find("button[type=submit]").HasAttribute("disabled")); });
        Assert.Equal("duplicate", cut.Find("#supplier-scenario").GetAttribute("value"));
        cut.Find("form").Submit(); cut.WaitForAssertion(() => Assert.Equal(2, handler.Posts.Count));
        Assert.Equal(handler.Posts[0], handler.Posts[1]);
    }

    [Fact]
    public void Fresh_company_change_cancels_wait_without_losing_original_request_or_disabling_next_scope()
    {
        var handler = new Handler(); using var context = Context(handler);
        var module = context.JSInterop.SetupModule("./js/test-company-controls.js"); module.Mode = JSRuntimeMode.Loose;
        var cut = context.RenderComponent<TestCompanyFreshControls>(p => p.Add(x => x.CompanyId, Company).Add(x => x.UserId, Actor));
        cut.WaitForAssertion(() => Assert.False(cut.Find("fieldset").HasAttribute("disabled")));
        cut.Find("#fresh-name").Change("Retained workshop"); cut.Find("#fresh-template").Change("fictional-workshop/1");
        cut.Find("#fresh-confirm").Change(true); cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Single(handler.Posts));
        var original = JsonSerializer.Deserialize<CreateFreshTestCompanyRequest>(handler.Posts[0].Body, Json)!;
        module.Setup<CreateFreshTestCompanyRequest?>("read", args => Equals(args.Arguments[1], Company) && Equals(args.Arguments[2], "fresh")).SetResult(original);

        cut.SetParametersAndRender(p => p.Add(x => x.CompanyId, OtherCompany));
        cut.WaitForAssertion(() => Assert.False(cut.Find("fieldset").HasAttribute("disabled")));
        Assert.DoesNotContain(module.Invocations["clear"], call => Equals(call.Arguments[1], Company));
        cut.SetParametersAndRender(p => p.Add(x => x.CompanyId, Company));
        cut.WaitForAssertion(() => { Assert.True(cut.Find("fieldset").HasAttribute("disabled")); Assert.False(cut.Find("button[type=submit]").HasAttribute("disabled")); });
        Assert.Equal("Retained workshop", cut.Find("#fresh-name").GetAttribute("value"));
        cut.Find("form").Submit(); cut.WaitForAssertion(() => Assert.Equal(2, handler.Posts.Count));
        Assert.Equal(handler.Posts[0], handler.Posts[1]);
    }

    private static TestContext Context(Handler handler)
    {
        var context = new TestContext().AddVirtualCompanyWebPresentationServices(); context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.JSInterop.SetupModule("./js/test-company-controls.js").Mode = JSRuntimeMode.Loose;
        var http = new HttpClient(handler) { BaseAddress = new("https://example.test") };
        context.Services.AddSingleton(new TestCompanyApiClient(http, new CompanyApiTransport(http), false));
        context.Services.AddSingleton(new OnboardingApiClient(http)); return context;
    }

    private sealed class Handler : HttpMessageHandler
    {
        public List<(Guid Company, string Body)> Posts = [];
        private readonly TaskCompletionSource firstResponse = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var company = Guid.Parse(request.Headers.GetValues("X-Company-Id").Single());
            Assert.Contains(company, new[] { Company, OtherCompany });
            var path = request.RequestUri!.AbsolutePath; object body;
            if (request.Method == HttpMethod.Post)
            {
                var raw = await request.Content!.ReadAsStringAsync(ct); Posts.Add((company, raw));
                // The server outcome is unknown when the component leaves this company.
                if (Posts.Count == 1) await firstResponse.Task.WaitAsync(ct);
                if (path.EndsWith("supplier-scenarios"))
                {
                    var p = JsonSerializer.Deserialize<RunTestCompanySupplierScenarioRequest>(raw, Json)!;
                    body = new TestCompanySupplierScenarioRunDto(new(Guid.NewGuid(), company, p.Input, "queued", DateTime.UtcNow, null, []), new("supplier-duplicate", 1, "hash"), p.Generation, "duplicate_review", p);
                }
                else
                {
                    var p = JsonSerializer.Deserialize<CreateFreshTestCompanyRequest>(raw, Json)!;
                    body = new FreshTestCompanyOperationDto(Guid.NewGuid(), company, p, "queued", DateTime.UtcNow, Guid.NewGuid(), p.Name, null, null);
                }
            }
            else body = path.Split('/').Last() switch
            {
                "templates" => TestCompanyScenarioFixtures.Templates,
                "capabilities" => TestCompanyScenarioFixtures.Scenarios,
                "execution" => new TestCompanyExecutionDiagnosticsDto(company, 7, "active", false, [], []),
                "setup" => new TestCompanySupplierBillSetupDto([new(Sender, "sender@invalid", "sales", true, false), new(Receiver, "receiver@invalid", "finance", false, true)], "Controlled transport", "SEK"),
                "supplier-scenarios" => Array.Empty<TestCompanySupplierScenarioRunDto>(),
                "supplier-bills" => Array.Empty<TestCompanySupplierBillRunDto>(),
                _ => Array.Empty<FreshTestCompanyOperationDto>()
            };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
        }
    }
}
