using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bunit;
using VirtualCompany.Api.Tests;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Shared.Contracts.Companies;
using VirtualCompany.Web.Pages;
using VirtualCompany.Web.Services;
namespace VirtualCompany.Web.Tests;
public sealed class TestCompanyCustomerInvoiceControlsTests
{
    [Theory]
    [InlineData("en", "Ledger entry", "Customer invoice 1")]
    [InlineData("sv-SE", "Bokföringspost", "Kundfaktura 1")]
    public void Completed_run_displays_the_accounting_record_in_the_users_language(string culture, string label, string stepTitle)
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new(culture);
            using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.JSInterop.SetupModule("./js/test-company-controls.js").Mode = JSRuntimeMode.Loose;
            var presentation = new VirtualCompany.Web.Localization.Formatting.CompanyPresentationContext();
            presentation.SetActiveCompany("America/New_York", "SEK");
            presentation.SetFormattingCulture(culture == "en" ? "en-GB" : culture);
            context.Services.AddSingleton<VirtualCompany.Web.Localization.Formatting.ILocalDateTimeFormatter>(new VirtualCompany.Web.Localization.Formatting.LocalDateTimeFormatter(presentation));
            var handler = new Handler { LoseResponse = false, IncludeLedger = true, CreatedUtc = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc) };
            using var http = new HttpClient(handler) { BaseAddress = new("https://example.test") };
            context.Services.AddSingleton(new TestCompanyApiClient(http, new CompanyApiTransport(http), false));
            var cut = context.RenderComponent<TestCompanyCustomerInvoiceControls>(p => p.Add(x => x.CompanyId, Company).Add(x => x.UserId, Guid.NewGuid()));
            cut.WaitForElement("#test-invoice-customer");
            cut.WaitForAssertion(() => Assert.False(cut.Find("button.btn-primary").HasAttribute("disabled")));
            cut.Find("#test-invoice-customer").Change(Customer.ToString());
            cut.Find("button.btn-primary").Click();
            cut.WaitForAssertion(() => Assert.Contains(label, cut.Find(".invoice-run").TextContent));
            Assert.Contains(stepTitle, cut.Find(".invoice-step h3").TextContent);
            Assert.Contains("07:00", cut.Find(".invoice-run summary").TextContent);
            Assert.DoesNotContain("TestRecord_ledger_entry", cut.Markup);
            Assert.DoesNotContain("invoice_01", cut.Find(".invoice-step h3").TextContent);
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = previous; }
    }
    private static readonly Guid Company = Guid.NewGuid(), Customer = Guid.NewGuid(), Draft = Guid.NewGuid(), Approval = Guid.NewGuid();
    [Fact] public void Native_invoice_approval_describes_issuance_and_current_total() {
        var formatted = ApprovalPresentationFormatter.Format(new ApprovalRequestViewModel { TargetEntityType = "customer_invoice_draft", TargetEntityId = Draft, Status = "pending", ThresholdContext = new() { ["grossTotal"] = System.Text.Json.Nodes.JsonValue.Create(1250m), ["currency"] = System.Text.Json.Nodes.JsonValue.Create("SEK") } });
        Assert.Equal("Customer invoice requires approval",formatted.DisplayTitle);Assert.Equal("1250 SEK",formatted.DisplayAmount);Assert.Contains("issuance",formatted.DisplayDecisionSummary);Assert.DoesNotContain("Approve payment",formatted.DisplayDecisionSummary);
    }
    [Fact] public void Lost_response_retries_original_snapshot_and_links_to_ordinary_work() {
        var handler = new Handler(); using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose; context.JSInterop.SetupModule("./js/test-company-controls.js").Mode = JSRuntimeMode.Loose;
        var http = new HttpClient(handler) { BaseAddress = new("https://example.test") }; context.Services.AddSingleton(new TestCompanyApiClient(http, new CompanyApiTransport(http), false));
        var cut = context.RenderComponent<TestCompanyCustomerInvoiceControls>(p => p.Add(x => x.CompanyId, Company).Add(x => x.UserId, Guid.NewGuid()));
        cut.WaitForElement("#test-invoice-customer"); cut.WaitForAssertion(() => Assert.False(cut.Find("button.btn-primary").HasAttribute("disabled")));
        cut.Find("#test-invoice-customer").Change(Customer.ToString()); cut.Find("#test-invoice-count").Change("2"); cut.Find("button.btn-primary").Click();
        cut.WaitForAssertion(() => Assert.Contains("Retry the same request", cut.Markup, StringComparison.OrdinalIgnoreCase));
        Assert.True(cut.Find("fieldset").HasAttribute("disabled")); cut.Find("button.btn-primary").Click();
        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count)); Assert.Equal(handler.Requests[0], handler.Requests[1]);
        cut.WaitForElement("a[href*='/finance/invoices/drafts/']");
        Assert.Contains($"companyId={Company}", cut.Find("a[href*='/finance/invoices/drafts/']").GetAttribute("href"));
        Assert.Contains("financeSource=operational", cut.Find("a[href*='/finance/invoices/drafts/']").GetAttribute("href"));
        Assert.Contains($"approvalId={Approval}", cut.Find("a[href*='/approvals']").GetAttribute("href"));
        Assert.DoesNotContain("Download issued PDF", cut.Markup);
    }
    [Fact] public async Task Typed_client_preserves_selected_sender_and_destination_in_company_context() {
        var handler = new Handler { LoseResponse = false }; using var http = new HttpClient(handler) { BaseAddress = new("https://example.test") }; var api = new TestCompanyApiClient(http,new CompanyApiTransport(http),false);
        var p = new GenerateTestCompanyCustomerInvoicesRequest("stable",Customer,1,73,new(2026,1,1),new(2026,1,31),"Consulting",2,100,"generic-exempt","exempt","delivery","receiver@example.invalid",Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),"TEST");
        var r = await api.GenerateInvoicesAsync(Company,p); Assert.Equal(p,r.Parameters); Assert.All(handler.Companies,x => Assert.Equal(Company.ToString(),x));
        await Assert.ThrowsAsync<TestCompanyApiException>(() => new TestCompanyApiClient(http,new CompanyApiTransport(http),true).InvoiceRunsAsync(Company));
    }
    private sealed class Handler : HttpMessageHandler {
        public bool LoseResponse = true; public bool IncludeLedger; public DateTime CreatedUtc = DateTime.UtcNow; public List<string> Requests = []; public List<string> Companies = []; private TestCompanyCustomerInvoiceRunDto? run;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct) {
            Companies.Add(request.Headers.GetValues("X-Company-Id").Single()); object body;
            if (request.Method == HttpMethod.Post) { var json = await request.Content!.ReadAsStringAsync(ct); Requests.Add(json); if(LoseResponse) { LoseResponse=false; throw new HttpRequestException("Lost response"); }
                var p=JsonSerializer.Deserialize<GenerateTestCompanyCustomerInvoicesRequest>(json,new JsonSerializerOptions(JsonSerializerDefaults.Web))!; run=new(Guid.NewGuid(),Company,p,IncludeLedger?"completed":"waiting",CreatedUtc,[new("invoice_01",IncludeLedger?"completed":"waiting",IncludeLedger?null:"approval",IncludeLedger?null:"Approval required",IncludeLedger?[new("ledger_entry",Guid.NewGuid(),"scenario")]:[new("customer_invoice_draft",Draft,"scenario"),new("approval_request",Approval,"scenario")])]); body=run;
            } else if(request.RequestUri!.AbsolutePath.EndsWith("setup")) body=new TestCompanyCustomerInvoiceSetupDto("SEK",[new(Customer,"Fictional customer")],[],[],[],[],["generic-exempt"],[]);
            else body=run is null ? Array.Empty<TestCompanyCustomerInvoiceRunDto>() : new[]{run};
            return new(HttpStatusCode.OK){Content=JsonContent.Create(body)};
        }
    }
}
