using System.Collections;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Resources;
using System.Text.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Shared.Contracts.Companies;
using VirtualCompany.Web.Localization.Shared;
using VirtualCompany.Web.Pages;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class TestCompanyScenarioControlsTests
{
    private static readonly Guid Company = Guid.NewGuid(), Actor = Guid.NewGuid(), Sender = Guid.NewGuid(), Receiver = Guid.NewGuid();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("normal")]
    [InlineData("duplicate")]
    [InlineData("missing-reference")]
    [InlineData("high-value")]
    [InlineData("credit-note")]
    [InlineData("overdue")]
    public void Scenario_selection_posts_shared_contract_and_only_supported_inputs(string scenario)
    {
        var handler = new Handler(); using var context = Context(handler);
        var cut = Supplier(context); Ready(cut);
        cut.Find("#supplier-scenario").Change(scenario);
        Assert.Equal(scenario == "missing-reference" ? 0 : 1, cut.FindAll("#supplier-reference").Count);
        Assert.Equal(scenario == "credit-note" ? 1 : 0, cut.FindAll("#supplier-original").Count);
        if (scenario == "credit-note") cut.Find("#supplier-original").Change(Guid.NewGuid().ToString());
        cut.Find("#supplier-sender").Change(Sender.ToString()); cut.Find("#supplier-receiver").Change(Receiver.ToString());
        cut.Find("form").Submit(); cut.WaitForAssertion(() => Assert.Single(handler.Posts));
        var request = JsonSerializer.Deserialize<RunTestCompanySupplierScenarioRequest>(handler.Posts.Single(), Json)!;
        Assert.Equal(scenario, request.Scenario); Assert.Equal(1, request.Version); Assert.Equal(7, request.Generation);
        Assert.Equal(scenario == "missing-reference" ? null : "PO-TEST-1", request.PurchaseReference);
        Assert.Equal(scenario == "credit-note", request.OriginalBillId.HasValue);
        Assert.Equal("SEK", request.Input.Currency);
        if (scenario is "duplicate" or "credit-note") Assert.Equal("1", cut.Find("#supplier-count").GetAttribute("max"));
        cut.WaitForAssertion(() => Assert.Contains("review required", cut.Markup));
        Assert.Contains($"/finance/bill-inbox/{handler.Detected:D}?companyId={Company:D}", cut.Markup);
        Assert.Contains("retained-scenario-hash", cut.Markup);
    }

    [Fact]
    public void Lost_response_refresh_restores_original_scenario_generation_and_full_snapshot()
    {
        var handler = new Handler { LoseResponse = true }; using var context = Context(handler);
        var module = context.JSInterop.SetupModule("./js/test-company-controls.js"); module.Mode = JSRuntimeMode.Loose;
        var cut = Supplier(context); Ready(cut);
        cut.Find("#supplier-scenario").Change("duplicate");
        cut.Find("#supplier-net").Change("123.45");
        cut.Find("#supplier-sender").Change(Sender.ToString()); cut.Find("#supplier-receiver").Change(Receiver.ToString());
        cut.Find("form").Submit(); cut.WaitForAssertion(() => Assert.Single(handler.Posts));
        cut.WaitForAssertion(() => Assert.True(cut.Find("fieldset").HasAttribute("disabled")));
        var retained = JsonSerializer.Deserialize<RunTestCompanySupplierScenarioRequest>(handler.Posts[0], Json)!;
        module.Setup<RunTestCompanySupplierScenarioRequest?>("read", args => Equals(args.Arguments[2], "supplier-scenario")).SetResult(retained);
        handler.Generation = 8;
        cut.Find("header button").Click(); Ready(cut, pending: true);
        Assert.Equal("duplicate", cut.Find("#supplier-scenario").GetAttribute("value"));
        cut.Find("form").Submit(); cut.WaitForAssertion(() => Assert.Equal(2, handler.Posts.Count));
        Assert.Equal(handler.Posts[0], handler.Posts[1]);
    }

    [Fact]
    public void Legacy_uncertain_request_uses_preserved_route_and_original_key()
    {
        var handler = new Handler(); using var context = Context(handler);
        var legacy = new SendTestCompanySupplierBillsRequest("original-r1-key", Sender, Receiver, "Retained supplier", 1, 73, new(2026, 10, 1), new(2026, 10, 31), "SEK");
        var module = context.JSInterop.SetupModule("./js/test-company-controls.js"); module.Mode = JSRuntimeMode.Loose;
        module.Setup<SendTestCompanySupplierBillsRequest?>("read", args => Equals(args.Arguments[2], "supplier")).SetResult(legacy);
        var cut = Supplier(context); Ready(cut, pending: true); cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Equal("original-r1-key", handler.Legacy?.IdempotencyKey)); Assert.Empty(handler.Posts);
    }

    [Fact]
    public void Permission_loss_removes_history_and_purges_only_actor_company_storage()
    {
        var handler = new Handler(); using var context = Context(handler);
        var module = context.JSInterop.SetupModule("./js/test-company-controls.js"); module.Mode = JSRuntimeMode.Loose;
        var cut = Supplier(context); Ready(cut);
        handler.Denied = true; cut.Find("header button").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("form")));
        cut.WaitForAssertion(() => Assert.Single(module.Invocations["clearScope"]));
        Assert.Equal(new object?[] { Actor, Company }, module.Invocations["clearScope"].Single().Arguments);
        Assert.DoesNotContain("retained-scenario-hash", cut.Markup);
    }

    [Fact]
    public void Actor_change_discards_previous_private_inputs()
    {
        var handler = new Handler(); using var context = Context(handler);
        var cut = Supplier(context); Ready(cut);
        cut.Find("#supplier-name").Change("Private previous supplier"); cut.Find("#supplier-reference").Change("PRIVATE-ORDER");
        cut.SetParametersAndRender(p=>p.Add(x=>x.UserId,Guid.NewGuid())); Ready(cut);
        Assert.DoesNotContain("Private previous supplier",cut.Markup); Assert.DoesNotContain("PRIVATE-ORDER",cut.Markup);
        Assert.Equal("Fictional Consulting Ltd",cut.Find("#supplier-name").GetAttribute("value"));
    }
    [Fact]
    public async Task Empty_company_cancellation_offline_and_error_paths_use_common_transport()
    {
        var handler = new Handler(); using var http = new HttpClient(handler) { BaseAddress = new("https://example.test") };
        var client = new TestCompanyApiClient(http, new CompanyApiTransport(http), false);
        await Assert.ThrowsAsync<ArgumentException>(() => client.TemplatesAsync(Guid.Empty));
        using var stop = new CancellationTokenSource(); stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SupplierScenariosAsync(Company, stop.Token));
        await Assert.ThrowsAsync<TestCompanyApiException>(() => new TestCompanyApiClient(http, new CompanyApiTransport(http), true).TemplatesAsync(Company));
        handler.Denied = true; var failure = await Assert.ThrowsAsync<TestCompanyApiException>(() => client.ExecutionAsync(Company));
        Assert.Equal(HttpStatusCode.Forbidden, failure.Status);
    }

    [Fact]
    public void Fresh_selection_posts_second_template_and_retains_pinned_recovery_provenance()
    {
        var handler = new Handler(); using var context = Context(handler);
        var cut = context.RenderComponent<TestCompanyFreshControls>(p => p.Add(x => x.CompanyId, Company).Add(x => x.UserId, Actor));
        cut.WaitForAssertion(() => Assert.False(cut.Find("fieldset").HasAttribute("disabled")));
        cut.Find("#fresh-template").Change("fictional-workshop/1"); cut.Find("#fresh-name").Change("New workshop"); cut.Find("#fresh-confirm").Change(true);
        Assert.Contains("3",cut.Find(".template-counts").TextContent);
        cut.Find("form").Submit(); cut.WaitForAssertion(() => Assert.NotNull(handler.Fresh));
        Assert.Equal("fictional-workshop/1", handler.Fresh!.TemplateVersion);
        cut.WaitForAssertion(() => Assert.Contains("fictional-workshop/1", cut.Find(".fresh-operation").TextContent));
        Assert.Contains("pinned-fresh-hash", cut.Markup);
        Assert.Contains("finance/accounting/setup", cut.Markup);
    }

    [Fact]
    public void Scenario_resources_have_complete_swedish_keys_and_compatible_formats()
    {
        var manager = new ResourceManager(typeof(TestCompanyScenariosResources));
        var en = manager.GetResourceSet(CultureInfo.InvariantCulture, true, true)!.Cast<DictionaryEntry>().ToDictionary(x => (string)x.Key, x => (string)x.Value!);
        var sv = manager.GetResourceSet(CultureInfo.GetCultureInfo("sv-SE"), true, true)!.Cast<DictionaryEntry>().ToDictionary(x => (string)x.Key, x => (string)x.Value!);
        Assert.Equal(en.Keys.Order(), sv.Keys.Order());
        foreach (var key in en.Keys) { Assert.False(string.IsNullOrWhiteSpace(sv[key])); Assert.Equal(System.Text.CompositeFormat.Parse(en[key]).MinimumArgumentCount, System.Text.CompositeFormat.Parse(sv[key]).MinimumArgumentCount); }
        Assert.Equal("Leverantörsscenarier", sv["ScenarioTitle"]);
    }

    private static IRenderedComponent<TestCompanySupplierControls> Supplier(TestContext context) => context.RenderComponent<TestCompanySupplierControls>(p => p.Add(x => x.CompanyId, Company).Add(x => x.UserId, Actor));
    private static void Ready(IRenderedComponent<TestCompanySupplierControls> cut, bool pending = false) => cut.WaitForAssertion(() => { Assert.NotEmpty(cut.FindAll("#supplier-scenario option")); Assert.Equal(pending, cut.Find("fieldset").HasAttribute("disabled")); });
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
        public bool Denied, LoseResponse;
        public long Generation = 7;
        public Guid Detected = Guid.NewGuid();
        public List<string> Posts = [];
        public SendTestCompanySupplierBillsRequest? Legacy;
        public CreateFreshTestCompanyRequest? Fresh;
        private TestCompanySupplierScenarioRunDto? scenario;
        private FreshTestCompanyOperationDto? fresh;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(Company.ToString(), r.Headers.GetValues("X-Company-Id").Single()); Assert.NotEmpty(r.Headers.GetValues("X-Correlation-Id"));
            if (Denied) return new(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new { detail = "Owner access removed" }) };
            var path = r.RequestUri!.AbsolutePath;
            object body;
            if (r.Method == HttpMethod.Post)
            {
                var raw = await r.Content!.ReadAsStringAsync(ct);
                if (path.EndsWith("supplier-scenarios"))
                {
                    Posts.Add(raw); if (LoseResponse) { LoseResponse = false; throw new HttpRequestException("lost"); }
                    var p = JsonSerializer.Deserialize<RunTestCompanySupplierScenarioRequest>(raw, Json)!;
                    var run = new TestCompanySupplierBillRunDto(Guid.NewGuid(), Company, p.Input, "waiting", DateTime.UtcNow, null,
                        [new("bill_01", "waiting", 1, "message-id", "controlled", "duplicate_review", null, [new("detected_bill", Detected, "scenario"), new("bill_duplicate_check", Guid.NewGuid(), "scenario")])]);
                    scenario = new(run, new("supplier-" + p.Scenario, 1, "retained-scenario-hash"), p.Generation, "duplicate_review", p) { ObservedOutcome = "expected_exception_observed" }; body = scenario;
                }
                else if (path.EndsWith("supplier-bills")) { Legacy = JsonSerializer.Deserialize<SendTestCompanySupplierBillsRequest>(raw, Json); body = new TestCompanySupplierBillRunDto(Guid.NewGuid(), Company, Legacy!, "queued", DateTime.UtcNow, null, []); }
                else { Fresh = JsonSerializer.Deserialize<CreateFreshTestCompanyRequest>(raw, Json); fresh = new(Guid.NewGuid(), Company, Fresh!, "waiting", DateTime.UtcNow, Guid.NewGuid(), Fresh!.Name, null, "Recovery required") { DefinitionHash = "pinned-fresh-hash", ExecutionGeneration = 7 }; body = fresh; }
            }
            else body = path.Split('/').Last() switch
            {
                "templates" => TestCompanyScenarioFixtures.Templates,
                "capabilities" => TestCompanyScenarioFixtures.Scenarios,
                "execution" => new TestCompanyExecutionDiagnosticsDto(Company, Generation, "active", false, [], []),
                "setup" => new TestCompanySupplierBillSetupDto([new(Sender,"sender@invalid","sales",true,false),new(Receiver,"receiver@invalid","finance",false,true)],"Controlled transport", "SEK"),
                "supplier-scenarios" => scenario is null ? Array.Empty<TestCompanySupplierScenarioRunDto>() : new[] { scenario },
                "supplier-bills" => scenario is null ? Array.Empty<TestCompanySupplierBillRunDto>() : new[] { scenario.Run },
                _ => fresh is null ? Array.Empty<FreshTestCompanyOperationDto>() : new[] { fresh }
            };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
        }
    }
}
