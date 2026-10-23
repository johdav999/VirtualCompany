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
using VirtualCompany.Shared.Contracts.Finance;
using VirtualCompany.Web.Localization.Shared;
using VirtualCompany.Web.Pages;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class TestCompanyFinanceControlsTests
{
    private static readonly Guid Company=Guid.NewGuid(),Actor=Guid.NewGuid(),Account=Guid.NewGuid(),Binding=Guid.NewGuid(),Invoice=Guid.NewGuid();
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    [Theory]
    [InlineData("customer_partial_receipt")]
    [InlineData("customer_full_receipt")]
    [InlineData("customer_overdue")]
    public void Customer_cases_use_actual_shared_inputs_and_ordinary_remaining_balance(string scenario)
    {
        var h=new Handler();using var c=Context(h);var cut=c.RenderComponent<TestCompanyCustomerScenarios>(p=>p.Add(x=>x.CompanyId,Company).Add(x=>x.UserId,Actor));Ready(cut);
        cut.Find("#customer-scenario").Change(scenario);cut.Find("#scenario-invoice").Change(Invoice.ToString());
        if(scenario!="customer_overdue"){cut.Find("#scenario-binding").Change(Binding.ToString());cut.Find("#scenario-amount").Change("100");}
        cut.Find("form").Submit();cut.WaitForAssertion(()=>Assert.Single(h.Posts));
        var request=JsonSerializer.Deserialize<RunTestCompanyCustomerScenarioRequest>(h.Posts[0].Body,Json)!;
        Assert.Equal(scenario,request.Scenario);Assert.Equal(7,request.Generation);Assert.Equal(Invoice,request.InvoiceId);
        Assert.Equal(scenario=="customer_overdue",request.Receipts.Count==0);Assert.Equal(scenario=="customer_overdue",request.BindingId is null);
        if(scenario!="customer_overdue")Assert.Equal(new TestCompanyCustomerReceiptInput(100,"SEK","TEST-INVOICE-1"),request.Receipts[0]);
        cut.WaitForAssertion(()=>Assert.Matches(@"150[.,]00",cut.Find(".customer-scenario-run strong").TextContent));
        Assert.Contains($"companyId={Company:D}",cut.Find(".customer-scenario-run a").GetAttribute("href"));Assert.Contains("financeSource=operational",cut.Markup);
    }
    [Fact]
    public void Partial_defaults_leave_a_balance_and_binding_choices_use_native_account_names()
    {
        var h=new Handler();using var c=Context(h);var cut=c.RenderComponent<TestCompanyCustomerScenarios>(p=>p.Add(x=>x.CompanyId,Company).Add(x=>x.UserId,Actor));Ready(cut);cut.Find("#scenario-invoice").Change(Invoice.ToString());
        Assert.Equal(125m,decimal.Parse(cut.Find("#scenario-amount").GetAttribute("value")!,CultureInfo.InvariantCulture));Assert.Contains("Simulated native account",cut.Find("#scenario-binding").TextContent);
        cut.Find("#customer-scenario").Change("customer_full_receipt");Assert.Equal(250m,decimal.Parse(cut.Find("#scenario-amount").GetAttribute("value")!,CultureInfo.InvariantCulture));
    }
    [Fact]
    public void Lost_response_refresh_and_company_change_recover_exact_customer_command()
    {
        var h=new Handler{LoseResponse=true};using var c=Context(h);var module=c.JSInterop.SetupModule("./js/test-company-controls.js");module.Mode=JSRuntimeMode.Loose;
        var cut=c.RenderComponent<TestCompanyCustomerScenarios>(p=>p.Add(x=>x.CompanyId,Company).Add(x=>x.UserId,Actor));Ready(cut);
        cut.Find("#scenario-invoice").Change(Invoice.ToString());cut.Find("#scenario-binding").Change(Binding.ToString());cut.Find("#scenario-amount").Change("123.45");cut.Find("form").Submit();cut.WaitForAssertion(()=>Assert.Single(h.Posts));
        var original=JsonSerializer.Deserialize<RunTestCompanyCustomerScenarioRequest>(h.Posts[0].Body,Json)!;
        module.Setup<RunTestCompanyCustomerScenarioRequest?>("read",a=>Equals(a.Arguments[1],Company)&&Equals(a.Arguments[2],"finance-customer-scenario")).SetResult(original);
        cut.SetParametersAndRender(p=>p.Add(x=>x.CompanyId,Guid.NewGuid()));Ready(cut);
        cut.SetParametersAndRender(p=>p.Add(x=>x.CompanyId,Company));cut.WaitForAssertion(()=>Assert.True(cut.Find("fieldset").HasAttribute("disabled")));
        h.Generation=8;cut.Find("header button").Click();cut.WaitForAssertion(()=>Assert.False(cut.Find("button[type=submit]").HasAttribute("disabled")));
        cut.Find("form").Submit();cut.WaitForAssertion(()=>Assert.Equal(2,h.Posts.Count));Assert.Equal(h.Posts[0],h.Posts[1]);
    }
    [Theory]
    [InlineData("customer", HttpStatusCode.BadRequest)]
    [InlineData("customer", HttpStatusCode.Conflict)]
    [InlineData("feed", HttpStatusCode.BadRequest)]
    [InlineData("feed", HttpStatusCode.Conflict)]
    [InlineData("setup", HttpStatusCode.BadRequest)]
    [InlineData("setup", HttpStatusCode.Conflict)]
    public void Definite_refusal_unlocks_the_form_for_a_corrected_request(string surface, HttpStatusCode status)
    {
        var h = new Handler { RejectNext = status };
        using var c = Context(h);
        var module = c.JSInterop.SetupModule("./js/test-company-controls.js");
        module.Mode = JSRuntimeMode.Loose;
        IRenderedFragment cut;
        if (surface == "customer")
        {
            var panel = c.RenderComponent<TestCompanyCustomerScenarios>(p => p.Add(x => x.CompanyId, Company).Add(x => x.UserId, Actor));
            Ready(panel); cut = panel;
            cut.Find("#scenario-invoice").Change(Invoice.ToString());
            cut.Find("#scenario-binding").Change(Binding.ToString());
        }
        else if (surface == "feed")
        {
            var panel = c.RenderComponent<TestCompanyFinanceExecution>(p => p.Add(x => x.CompanyId, Company).Add(x => x.UserId, Actor));
            Ready(panel); cut = panel;
            cut.Find("#feed-binding").Change(Binding.ToString());
            cut.Find("#feed-reference").Change("Original reference");
            cut.Find("#feed-counterparty").Change("Fictional supplier");
        }
        else
        {
            var panel = c.RenderComponent<TestCompanyFinanceSetup>(p => p.Add(x => x.CompanyId, Company).Add(x => x.UserId, Actor));
            Ready(panel); cut = panel;
            cut.Find("#test-bank-account").Change(Account.ToString());
        }

        cut.Find("form").Submit();
        cut.WaitForAssertion(() =>
        {
            Assert.Single(h.Posts);
            Assert.Contains("Binding changed", cut.Find("[role=alert]").TextContent);
            Assert.False(cut.Find("fieldset").HasAttribute("disabled"));
        });
        var kind = surface switch { "customer" => "finance-customer-scenario", "feed" => "finance-bank-input", _ => "finance-bank-binding" };
        Assert.Contains(module.Invocations["clear"], invocation => invocation.Arguments.SequenceEqual(new object?[] { Actor, Company, kind }));

        if (surface == "customer") cut.Find("#scenario-amount").Change("75");
        else if (surface == "feed") cut.Find("#feed-reference").Change("Corrected reference");
        else cut.Find("#test-bank-outcome").Change("rejected");
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Equal(2, h.Posts.Count));
        Assert.Equal(h.Posts[0].Path, h.Posts[1].Path);
        Assert.NotEqual(h.Posts[0].Body, h.Posts[1].Body);
        if (surface == "customer")
        {
            var original = JsonSerializer.Deserialize<RunTestCompanyCustomerScenarioRequest>(h.Posts[0].Body, Json)!;
            var corrected = JsonSerializer.Deserialize<RunTestCompanyCustomerScenarioRequest>(h.Posts[1].Body, Json)!;
            Assert.NotEqual(original.IdempotencyKey, corrected.IdempotencyKey);
            Assert.Equal(75, Assert.Single(corrected.Receipts).Amount);
        }
        else if (surface == "feed")
            Assert.Equal("Corrected reference", Assert.Single(JsonSerializer.Deserialize<InsertSimulatedBankInputsRequest>(h.Posts[1].Body, Json)!.Inputs).Reference);
        else
            Assert.Equal("rejected", JsonSerializer.Deserialize<ConfigureSimulatedBankRequest>(h.Posts[1].Body, Json)!.PaymentOutcome);
    }

    [Fact]
    public void Permission_loss_clears_private_scenario_history_and_actor_company_storage()
    {
        var h=new Handler();using var c=Context(h);var module=c.JSInterop.SetupModule("./js/test-company-controls.js");module.Mode=JSRuntimeMode.Loose;var cut=c.RenderComponent<TestCompanyCustomerScenarios>(p=>p.Add(x=>x.CompanyId,Company).Add(x=>x.UserId,Actor));Ready(cut);
        h.Denied=true;cut.Find("header button").Click();cut.WaitForAssertion(()=>Assert.Empty(cut.FindAll("form")));
        cut.WaitForAssertion(()=>Assert.Contains(module.Invocations["clearScope"],x=>x.Arguments.SequenceEqual(new object?[]{Actor,Company})));
        Assert.DoesNotContain("TEST-INVOICE-1",cut.Markup);
    }
    [Fact]
    public void Bank_configuration_uses_account_currency_generation_then_reloads_revocation_and_unavailable_accounting()
    {
        var h=new Handler();using var c=Context(h);var cut=c.RenderComponent<TestCompanyFinanceSetup>(p=>p.Add(x=>x.CompanyId,Company).Add(x=>x.UserId,Actor));Ready(cut);
        Assert.Contains("No operator-authorised organisation",cut.Markup);Assert.Empty(cut.FindAll("#test-accounting-connection"));
        cut.Find("#test-bank-account").Change(Account.ToString());cut.Find("form").Submit();cut.WaitForAssertion(()=>Assert.Single(h.Posts));
        var request=JsonSerializer.Deserialize<ConfigureSimulatedBankRequest>(h.Posts[0].Body,Json)!;Assert.Equal(new(Account,7,"SEK","completed"),request);
        cut.Find("button.btn-outline-danger").Click();cut.WaitForAssertion(()=>Assert.Contains("Revoked",cut.Markup));Assert.True(cut.Find("button.btn-outline-danger").HasAttribute("disabled"));
    }
    [Fact]
    public void Any_panel_access_loss_removes_all_private_finance_panels()
    {
        var h=new Handler();using var c=Context(h);c.Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().NavigateTo($"/settings/test-company/finance?companyId={Company:D}");var cut=c.RenderComponent<TestCompanyFinance>();cut.WaitForElement("#scenario-invoice");cut.WaitForElement("#test-bank-account");
        h.Denied=true;cut.Find("[data-testid=finance-test-setup] header button").Click();cut.WaitForAssertion(()=>Assert.Empty(cut.FindAll("form")));Assert.DoesNotContain("TEST-INVOICE-1",cut.Markup);Assert.Contains("Active owner access",cut.Markup);
    }
    [Fact]
    public void Synthetic_input_lost_response_retries_identical_business_key_and_bounded_value()
    {
        var h=new Handler{LoseResponse=true};using var c=Context(h);var cut=c.RenderComponent<TestCompanyFinanceExecution>(p=>p.Add(x=>x.CompanyId,Company).Add(x=>x.UserId,Actor));Ready(cut);
        cut.Find("#feed-binding").Change(Binding.ToString());cut.Find("#feed-reference").Change("Retained reference");cut.Find("#feed-counterparty").Change("Fictional supplier");cut.Find("#feed-amount").Change("-123.45");
        cut.Find("form").Submit();cut.WaitForAssertion(()=>Assert.Single(h.Posts));cut.WaitForAssertion(()=>Assert.True(cut.Find("fieldset").HasAttribute("disabled")));
        cut.Find("form").Submit();cut.WaitForAssertion(()=>Assert.Equal(2,h.Posts.Count));Assert.Equal(h.Posts[0],h.Posts[1]);
        var request=JsonSerializer.Deserialize<InsertSimulatedBankInputsRequest>(h.Posts[0].Body,Json)!;Assert.Equal(7,request.Generation);Assert.Equal(Binding,request.BindingId);Assert.Equal(-123.45m,Assert.Single(request.Inputs).Amount);Assert.Equal("SEK",request.Inputs[0].Currency);
    }
    [Fact]
    public async Task Finance_reads_refuse_offline_empty_context_and_preserve_cancellation_and_status()
    {
        var h=new Handler();using var http=new HttpClient(h){BaseAddress=new("https://example.test")};var api=new FinanceApiClient(http);
        await Assert.ThrowsAsync<ArgumentException>(()=>api.TestBankAsync(Guid.Empty));
        await Assert.ThrowsAsync<FinanceApiException>(()=>new FinanceApiClient(http,useOfflineMode:true).TestAccountingAsync(Company));
        using var stop=new CancellationTokenSource();stop.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>api.CustomerScenarioSetupAsync(Company,stop.Token));
        h.Denied=true;var failure=await Assert.ThrowsAsync<FinanceApiException>(()=>api.TestBankAsync(Company));Assert.Equal(HttpStatusCode.Forbidden,failure.StatusCode);
    }
    [Fact]
    public void Finance_resources_match_swedish_keys_and_format_arguments()
    {
        var manager=new ResourceManager(typeof(TestCompanyFinanceResources));var en=manager.GetResourceSet(CultureInfo.InvariantCulture,true,true)!.Cast<DictionaryEntry>().ToDictionary(x=>(string)x.Key,x=>(string)x.Value!);var sv=manager.GetResourceSet(CultureInfo.GetCultureInfo("sv-SE"),true,true)!.Cast<DictionaryEntry>().ToDictionary(x=>(string)x.Key,x=>(string)x.Value!);
        Assert.Equal(en.Keys.Order(),sv.Keys.Order());foreach(var key in en.Keys){Assert.False(string.IsNullOrWhiteSpace(sv[key]));Assert.Equal(System.Text.CompositeFormat.Parse(en[key]).MinimumArgumentCount,System.Text.CompositeFormat.Parse(sv[key]).MinimumArgumentCount);}
    }
    private static void Ready<T>(IRenderedComponent<T> cut)where T:Microsoft.AspNetCore.Components.IComponent=>cut.WaitForAssertion(()=>Assert.False(cut.Find("fieldset").HasAttribute("disabled")));
    private static TestContext Context(Handler h){var c=new TestContext().AddVirtualCompanyWebPresentationServices();c.JSInterop.Mode=JSRuntimeMode.Loose;c.JSInterop.SetupModule("./js/test-company-controls.js").Mode=JSRuntimeMode.Loose;var http=new HttpClient(h){BaseAddress=new("https://example.test")};c.Services.AddSingleton(new FinanceApiClient(http));c.Services.AddSingleton(new TestCompanyApiClient(http,new CompanyApiTransport(http),false));c.Services.AddSingleton(new OnboardingApiClient(http));return c;}
    private sealed class Handler:HttpMessageHandler
    {
        public bool Denied,LoseResponse,Revoked;public HttpStatusCode? RejectNext;public long Generation=7;public List<(string Path,string Body)>Posts=[];private TestCompanyCustomerScenarioRunDto? run;
        private SimulatedBankBindingDto Bank=>new(Binding,Binding,Account,7,"SEK","completed",Revoked,"fingerprint",Available:!Revoked);
        protected override async Task<HttpResponseMessage>SendAsync(HttpRequestMessage r,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();if(r.RequestUri!.AbsolutePath!="/api/auth/me"){Assert.NotEmpty(r.Headers.GetValues("X-Company-Id"));Assert.NotEmpty(r.Headers.GetValues("X-Correlation-Id"));}
            if(Denied)return new(HttpStatusCode.Forbidden){Content=JsonContent.Create(new{detail="Owner access removed"})};
            var path=r.RequestUri!.AbsolutePath;object body;
            if(r.Method==HttpMethod.Post){var raw=await r.Content!.ReadAsStringAsync(ct);Posts.Add((path,raw));if(RejectNext is {} refused){RejectNext=null;return new(refused){Content=JsonContent.Create(new{detail="Binding changed. Refresh setup and correct this request."})};}if(LoseResponse){LoseResponse=false;throw new HttpRequestException("Lost response");}
                if(path.EndsWith("customer-scenarios")){var p=JsonSerializer.Deserialize<RunTestCompanyCustomerScenarioRequest>(raw,Json)!;run=new(Guid.NewGuid(),Company,p.Generation,p,"completed",150,"partially_paid",[new("receipt","completed","receipt_reconciled",null,[new("finance_invoice",Invoice,$"/finance/invoices/{Invoice:D}")])]);body=run;}
                else if(path.EndsWith("transactions")){var p=JsonSerializer.Deserialize<InsertSimulatedBankInputsRequest>(raw,Json)!;body=p.Inputs.Select(x=>new SimulatedBankTransactionDto(Guid.NewGuid(),x.BusinessKey,x.Amount,x.Currency,x.BookedUtc,x.Reference,x.Counterparty,null)).ToArray();}
                else if(path.EndsWith("revoke")){Revoked=true;body=true;}else body=Bank;
            }else body=path switch{
                "/api/auth/me"=>new CurrentUserContextViewModel{User=new(){Id=Actor},Memberships=[new(){CompanyId=Company,CompanyName="P10 test",MembershipRole="owner",Status="active",IsTestCompany=true}],ActiveCompany=new(){CompanyId=Company,IsTestCompany=true}},
                var p when p.EndsWith("customer-scenarios/setup")=>new TestCompanyCustomerScenarioSetupDto(DateOnly.FromDateTime(DateTime.UtcNow),new[]{"customer_partial_receipt","customer_full_receipt","customer_overdue"}.Select(x=>new TestCompanyCustomerScenarioChoiceDto(new(x,1,"hash"),true,"ready")).ToArray(),[new(Invoice,"TEST-INVOICE-1","SEK",DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),250,$"/finance/invoices/{Invoice}")],new([Bank]),true),
                var p when p.EndsWith("customer-scenarios")=>run is null?Array.Empty<TestCompanyCustomerScenarioRunDto>():new[]{run},
                var p when p.EndsWith("simulated-bank")=>new SimulatedBankSetupDto([Bank]),
                var p when p.EndsWith("execution")=>new TestCompanyExecutionDiagnosticsDto(Company,Generation,"active",false,[],[]),
                var p when p.EndsWith("bank-connections")=>new VirtualCompany.Application.Finance.BankConnectionStatusResult([],[],[new(Account,"Simulated native account","•••• 1930","SEK",true)]),
                var p when p.EndsWith("payment-batches")=>new VirtualCompany.Application.Finance.PaymentBatchListDto([],0,0,0,[]),
                var p when p.EndsWith("reconciliation")=>new VirtualCompany.Application.Finance.BankReconciliationWorkspaceDto([],new Dictionary<string,int>()),
                var p when p.EndsWith("transactions")=>Array.Empty<SimulatedBankTransactionDto>(),
                var p when p.EndsWith("accounting")=>new TestCompanyAccountingSetupDto([new("fortnox","dedicated_test_organisation",false,"unavailable","No operator-authorised organisation",[])],null),
                _=>Array.Empty<TestCompanyAccountingOperationDto>()};
            return new(HttpStatusCode.OK){Content=JsonContent.Create(body)};
        }
    }
}
