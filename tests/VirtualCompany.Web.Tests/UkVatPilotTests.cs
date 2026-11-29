using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Components.Finance;
using VirtualCompany.Web.Pages.Finance;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class UkVatPilotTests
{
    private static readonly Guid Company = Guid.Parse("0b66af7a-15ab-43bb-a8ea-66a06eaf47cd");
    private static readonly Guid Output = Guid.Parse("6ab22a8a-f131-42c6-9a88-176410583d86");
    private static readonly Guid Input = Guid.Parse("3c7cf3f8-caa4-415b-9a03-242907942719");
    private static readonly Guid Bill = Guid.Parse("45ea830a-24ed-4f10-9368-8d7d630c7432");
    [Fact]
    public void Pilot_shows_guided_flows_and_blocks_connection_until_configured()
    {
        using var context = Context();
        var page = context.RenderComponent<UkVatPilotPage>(p => p.Add(x => x.CompanyId, Company));
        page.WaitForAssertion(() => Assert.Contains("application credentials are not configured", page.Markup));
        Assert.Contains("1. Upgrade bookkeeping", page.Markup); Assert.Contains("2. Supplier invoice evidence", page.Markup);
        Assert.Contains("3. HMRC sandbox", page.Markup); Assert.Contains("Sandbox only", page.Markup);
        Assert.True(page.FindAll("button").Single(x => x.TextContent == "Connect sandbox").HasAttribute("disabled"));
        Assert.DoesNotContain("Queue sandbox submission", page.Markup);
        // Retain the actual rendered component markup for offline visual inspection; this is not a live-provider test.
        var root = Root(); var css = File.ReadAllText(Path.Combine(root, "src/VirtualCompany.Web/Pages/Finance/UkVatPilotPage.razor.css")).Replace("::deep ", "");
        foreach (var stylesheet in new[] { "src/VirtualCompany.Web/wwwroot/lib/bootstrap/dist/css/bootstrap.min.css", "src/VirtualCompany.Web/wwwroot/css/app.css", "src/VirtualCompany.Web/obj/Debug/net9.0/scopedcss/bundle/VirtualCompany.Web.styles.css" })
            if (File.Exists(Path.Combine(root, stylesheet))) css = File.ReadAllText(Path.Combine(root, stylesheet)) + css;
        Directory.CreateDirectory(Path.Combine(root, "artifacts/uk-pilot-uat"));
        File.WriteAllText(Path.Combine(root, "artifacts/uk-pilot-uat/pilot-render.html"), "<!doctype html><html><head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'><style>body{font-family:Inter,Arial,sans-serif;background:#F7F9FC;color:#172033;margin:0;padding:28px}a{color:#2563eb}button,input,select{font:inherit}.accounting-navigation{display:flex;flex-wrap:wrap;gap:12px}.finance-page-layout{max-width:1450px;margin:auto}" + css + "</style></head><body>" + page.Markup + "</body></html>");
    }
    [Fact]
    public void Upgrade_requires_review_and_confirmation_and_invalidates_when_date_changes()
    {
        using var context = Context();
        var component = context.RenderComponent<UkVatUpgradePanel>(p => p.Add(x => x.CompanyId, Company));
        component.WaitForElement("input[type=date]");
        Assert.DoesNotContain("Apply reviewed upgrade", component.Markup);
        component.FindAll("button").Single(x => x.TextContent == "Preview upgrade").Click();
        component.WaitForAssertion(() => Assert.Contains("Apply reviewed upgrade", component.Markup));
        Assert.True(component.FindAll("button").Single(x => x.TextContent == "Apply reviewed upgrade").HasAttribute("disabled"));
        component.Find("input[type=checkbox]").Change(true);
        Assert.False(component.FindAll("button").Single(x => x.TextContent == "Apply reviewed upgrade").HasAttribute("disabled"));
        component.Find("input[type=date]").Change("2027-02-01");
        Assert.DoesNotContain("Apply reviewed upgrade", component.Markup);
    }
    [Fact]
    public void Supplier_evidence_requires_review_then_registers_the_selected_source_and_exact_amounts()
    {
        var handler = new Handler { IncludeSupplier = true };
        using var context = Context(handler);
        var component = context.RenderComponent<UkSupplierEvidencePanel>(p => p.Add(x => x.CompanyId, Company));
        component.WaitForElement("select").Change(Bill.ToString());
        component.WaitForAssertion(() => Assert.Contains("Review invoice evidence", component.Markup));
        Assert.DoesNotContain("Register reviewed evidence", component.Markup);
        void Change(string label, string value) => component.FindAll("label").Single(x => x.TextContent.Trim().StartsWith(label, StringComparison.Ordinal)).QuerySelector("input")!.Change(value);
        Change("Supplier GB VAT", "GB123456789"); Change("Address", "1 High Street"); Change("Postal code", "SW1A1AA"); Change("City", "London");
        Change("Payment terms", "30 days"); Change("Description", "Office supplies"); Change("Net amount", "100"); Change("VAT amount", "20");
        component.Find("input[type=checkbox]").Change(true);
        component.FindAll("button").Single(x => x.TextContent == "Review invoice evidence").Click();
        component.WaitForAssertion(() => Assert.Contains("Register reviewed evidence", component.Markup));
        component.FindAll("button").Single(x => x.TextContent == "Register reviewed evidence").Click();
        component.WaitForAssertion(() => Assert.Contains("Invoice BILL-100 registered", component.Markup));
        using var body = JsonDocument.Parse(handler.Registration!);
        Assert.Equal(Bill, body.RootElement.GetProperty("sourceRecordId").GetGuid());
        var document = body.RootElement.GetProperty("document");
        Assert.Equal(120m, document.GetProperty("grossTotal").GetDecimal());
        Assert.Equal(20m, document.GetProperty("vatTotal").GetDecimal());
        Assert.True(document.GetProperty("ukDomesticVatAttested").GetBoolean());
        Assert.Equal("imported", document.GetProperty("authority").GetString());
    }

    private static TestContext Context(Handler? handler = null)
    {
        var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var http = new HttpClient(handler ?? new Handler()) { BaseAddress = new("http://localhost/") };
        context.Services.AddSingleton(new OnboardingApiClient(http));
        context.Services.AddSingleton(new FinanceApiClient(new CompanyApiTransport(http), useOfflineMode: false));
        context.Services.AddSingleton<FinanceAccessResolver>();
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/finance/accounting/uk-vat-pilot?companyId={Company:D}");
        return context;
    }
    private sealed class Handler : HttpMessageHandler
    {
        public bool IncludeSupplier; public string? Registration;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/register-imported")) Registration = await request.Content!.ReadAsStringAsync(ct);
            object result = path switch
            {
                var p when p.EndsWith("/register-imported") => new { id = Guid.NewGuid(), documentNumber = "BILL-100", snapshotHash = "retained-checksum" },
                var p when p.EndsWith("/statutory-documents/preview") => new { isAllowed = true, issues = Array.Empty<object>() },
                var p when IncludeSupplier && p.EndsWith("/bills") => new[] { new { id = Bill, billNumber = "BILL-100", amount = 120m, currency = "GBP" } },
                var p when IncludeSupplier && p.EndsWith($"/bills/{Bill}") => new { id = Bill, counterpartyId = Input, counterpartyName = "Supplier Ltd", billNumber = "BILL-100", amount = 120m, currency = "GBP", receivedUtc = "2026-08-20T00:00:00Z", dueUtc = "2026-09-20T00:00:00Z" },
                var p when p.EndsWith("/hmrc-sandbox/status") => new { isConfigured = false, isConnected = false, environment = "sandbox", explanation = "HMRC sandbox application credentials are not configured. Live filing is unavailable." },
                var p when p.EndsWith("/setup-status") => new { companyId = Company, isConfigured = true, configuration = new { policyPackKey = "uk-limited-company-bookkeeping", policyPackVersion = "1.0.0", baseCurrency = "GBP", version = 1 } },
                var p when p.EndsWith("/accounts") => new[] { new { id = Output, code = "2201", name = "Output VAT", accountClass = "liability" }, new { id = Input, code = "1103", name = "Input VAT", accountClass = "asset" } },
                var p when p.EndsWith("/policy-pack/preview") => new { isAllowed = true, effectiveFrom = "2027-01-01", issues = Array.Empty<object>(), warnings = Array.Empty<object>() },
                var p when p.EndsWith("/submissions") || p.EndsWith("/returns") || p.EndsWith("/bills") => Array.Empty<object>(),
                _ => new CurrentUserContextViewModel { ActiveCompany = new() { CompanyId = Company, CompanyName = "UK pilot", MembershipRole = "owner", Status = "active" }, Memberships = [new() { CompanyId = Company, CompanyName = "UK pilot", MembershipRole = "owner", Status = "active" }] }
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result) };
        }
    }
    private static string Root() { var directory = new DirectoryInfo(AppContext.BaseDirectory); while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src"))) directory = directory.Parent; return directory!.FullName; }
}
