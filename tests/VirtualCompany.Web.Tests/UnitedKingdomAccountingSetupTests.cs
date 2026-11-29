using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Pages.Finance;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class UnitedKingdomAccountingSetupTests
{
    private static readonly Guid Company = Guid.Parse("ab1eaa11-577a-4789-874a-c362bbd1e6e1");

    [Fact]
    public void Selecting_uk_pack_defaults_gbp_and_keeps_the_four_step_bookkeeping_flow()
    {
        using var context = CreateContext(out var handler);
        var page = context.RenderComponent<AccountingSetupPage>(p => p.Add(x => x.CompanyId, Company));
        page.WaitForElement("#policy-pack").Change("uk-limited-company-bookkeeping|1.0.0");
        page.WaitForAssertion(() => Assert.Equal("GBP", page.Find("#base-currency").GetAttribute("value")));
        Assert.Contains("UK limited-company bookkeeping", page.Markup);
        Assert.Contains("UK VAT calculation and filing are unavailable", page.Markup);
        Assert.DoesNotContain("id=\"legal-identity-title\"", page.Markup);
        Assert.DoesNotContain("id=\"statutory-readiness-title\"", page.Markup);
        Assert.Equal(4, page.FindAll(".accounting-stepper__step").Count);
        Assert.Equal("GBP", handler.LastPreviewCurrency);
        Assert.Equal("uk-limited-company-bookkeeping", handler.LastPreviewPack);
    }

    [Fact]
    public void Configured_uk_company_does_not_show_a_leftover_swedish_profile_as_its_setup()
    {
        using var context = CreateContext(out _, configured: true);
        var page = context.RenderComponent<AccountingSetupPage>(p => p.Add(x => x.CompanyId, Company));
        page.WaitForElement("#accounting-setup-complete-title");
        Assert.Contains("GBP", page.Markup);
        Assert.Contains("UK VAT calculation and filing are unavailable", page.Markup);
        Assert.DoesNotContain("id=\"statutory-readiness-title\"", page.Markup);
        Assert.DoesNotContain("id=\"legal-identity-title\"", page.Markup);
    }

    [Fact]
    public void Existing_uk_bookkeeping_company_can_prepare_its_vat_legal_profile()
    {
        using var context = CreateContext(out _, configured: true);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/finance/accounting/setup?companyId={Company}&ukVatUpgrade=true");
        var page = context.RenderComponent<AccountingSetupPage>(p => p.Add(x => x.CompanyId, Company));
        page.WaitForElement("#legal-identity-title");
        Assert.Equal(6, page.FindAll(".accounting-stepper__step").Count);
        Assert.Contains("Company registration number", page.Markup);
        Assert.Contains("GBP", page.Markup);
    }

    [Fact]
    public void Uk_vat_pack_opens_country_appropriate_legal_profile_steps()
    {
        using var context = CreateContext(out var handler);
        var page = context.RenderComponent<AccountingSetupPage>(p => p.Add(x => x.CompanyId, Company));
        page.WaitForElement("#policy-pack").Change("uk-domestic-vat-candidate|1.0.0");
        page.WaitForElement("#legal-identity-title");
        Assert.Equal(6, page.FindAll(".accounting-stepper__step").Count);
        Assert.Contains("Company registration number", page.Markup);
        Assert.Equal("GBP", page.Find("#accounting-currency").GetAttribute("value"));
        Assert.Equal("GBP", handler.LastPreviewCurrency);
    }

    private static TestContext CreateContext(out SetupHandler handler, bool configured = false)
    {
        var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        handler = new SetupHandler(configured);
        var http = new HttpClient(handler) { BaseAddress = new("http://localhost/") };
        context.Services.AddSingleton(new OnboardingApiClient(http));
        context.Services.AddSingleton(new FinanceApiClient(new CompanyApiTransport(http), useOfflineMode: false));
        context.Services.AddSingleton<FinanceAccessResolver>();
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/finance/accounting/setup?companyId={Company}");
        return context;
    }

    private sealed class SetupHandler(bool configured) : HttpMessageHandler
    {
        public string? LastPreviewCurrency { get; private set; }
        public string? LastPreviewPack { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/policy-packs")) return Json(new[]
            {
                new { packKey = "country-neutral", packVersion = "1.0.0", displayName = "General bookkeeping", countryOrRegion = (string?)null,
                    isCountryNeutral = true, complianceNotice = "General bookkeeping only", chartTemplates = new[] { new { templateKey = "generic-accrual", displayName = "Generic", accountCount = 6 } } },
                new { packKey = "uk-limited-company-bookkeeping", packVersion = "1.0.0", displayName = "United Kingdom · limited company bookkeeping", countryOrRegion = (string?)"GB",
                    isCountryNeutral = false, complianceNotice = "UK VAT calculation and filing are unavailable", chartTemplates = new[] { new { templateKey = "uk-limited-company-starter", displayName = "UK starter", accountCount = 45 } } },
                new { packKey = "uk-domestic-vat-candidate", packVersion = "1.0.0", displayName = "Great Britain VAT candidate", countryOrRegion = (string?)"GB",
                    isCountryNeutral = false, complianceNotice = "Draft returns only", chartTemplates = new[] { new { templateKey = "uk-domestic-vat-starter", displayName = "UK VAT", accountCount = 47 } } }
            });
            if (path.EndsWith("/setup-status")) return Json(new
            {
                companyId = Company, isConfigured = configured, isReady = configured, missingLegalFacts = Array.Empty<string>(),
                statutoryProfile = new { exists = configured, missingFacts = Array.Empty<string>() },
                configuration = configured ? new { baseCurrency = "GBP", fiscalYearStartMonth = 1, fiscalYearStartDay = 1,
                    policyPackKey = "uk-limited-company-bookkeeping", policyPackVersion = "1.0.0" } : null
            });
            if (path.EndsWith("/setup/preview"))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                LastPreviewCurrency = body.RootElement.GetProperty("baseCurrency").GetString();
                LastPreviewPack = body.RootElement.GetProperty("policyPackKey").GetString();
                return Json(new { companyId = Company, isValid = true, baseCurrency = LastPreviewCurrency,
                    accounts = Array.Empty<object>(), issues = Array.Empty<object>(), warnings = Array.Empty<object>(), taxRules = Array.Empty<object>(),
                    periods = Array.Empty<object>(), voucherSeries = Array.Empty<object>() });
            }
            if (path.Contains("series")) return Json(Array.Empty<object>());
            return Json(new CurrentUserContextViewModel
            {
                ActiveCompany = new() { CompanyId = Company, CompanyName = "UK test company", MembershipRole = "owner", Status = "active" },
                Memberships = [new() { CompanyId = Company, CompanyName = "UK test company", MembershipRole = "owner", Status = "active" }]
            });
        }

        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }
}
