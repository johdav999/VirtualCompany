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

public sealed class XeroAccountingAuthorityPageTests
{
    [Fact]
    public void Reviews_a_period_then_reconciles_before_activating_Xero_without_a_ledger_transfer()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var fixture = new Fixture();
        var http = new HttpClient(fixture) { BaseAddress = new("http://localhost/") };
        context.Services.AddSingleton(new OnboardingApiClient(http));
        context.Services.AddSingleton(new FinanceApiClient(new CompanyApiTransport(http), useOfflineMode: false));
        context.Services.AddSingleton<FinanceAccessResolver>();
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/finance/accounting/connections?companyId={fixture.Company}");
        var page = context.RenderComponent<AccountingConnectionsPage>(p => p.Add(x => x.CompanyId, fixture.Company));
        var panel = ".accounting-migration-start-card";
        page.WaitForElement($"{panel} select");
        page.Find($"{panel} select").Change("external:xero");
        page.Find($"{panel} textarea").Change("We already maintain the UK books in Xero.");
        page.Find($"{panel} button").Click();
        var preview = "[data-testid='authority-period-preview']";
        page.WaitForElement(preview);
        Assert.False(page.Find($"{preview} button").HasAttribute("disabled"));
        // A different boundary needs a new review.
        page.FindAll($"{panel} select")[1].Change(fixture.Second.ToString());
        Assert.Empty(page.FindAll(preview));
        page.Find($"{panel} button").Click();
        page.WaitForElement($"{preview} button").Click();
        page.WaitForElement("#authority-reconciliation");
        var checks = "#authority-reconciliation";
        Assert.True(page.FindAll($"{checks} button")[1].HasAttribute("disabled"));
        for (var index = 0; index < 3; index++)
            page.FindAll($"{checks} input[type=checkbox]")[index].Change(true);
        page.Find($"{checks} textarea").Change("Reviewed opening bank balances, trial balance and customer mapping.");
        page.FindAll($"{checks} button")[0].Click();
        page.WaitForAssertion(() => Assert.False(page.FindAll($"{checks} button")[1].HasAttribute("disabled")));
        page.FindAll($"{checks} button")[1].Click();
        page.WaitForAssertion(() =>
        {
            Assert.Equal(3, fixture.State);
            Assert.Empty(page.FindAll(checks));
        });
    }

    private sealed class Fixture : HttpMessageHandler
    {
        public Guid Company { get; } = Guid.NewGuid();
        private readonly Guid _first = Guid.NewGuid();
        public Guid Second { get; } = Guid.NewGuid();
        private readonly Guid _cutover = Guid.NewGuid();
        private Guid _reviewPeriod;
        public int State { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/provider-switches"))
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                return Json(Array.Empty<object>());
            }
            if (path.EndsWith("/fiscal-years"))
                return Json(new[] { new { periods = new[] {
                    new { id = _first, name = "November", startDate = "2026-11-01" },
                    new { id = Second, name = "December", startDate = "2026-12-01" } } } });
            if (path.EndsWith("/authority")) return Authority();
            if (path.Contains("/authority/"))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var item = body.RootElement;
                if (path.EndsWith("/preview"))
                {
                    Assert.Equal("external_provider", item.GetProperty("targetAuthority").GetString());
                    Assert.Equal("xero", item.GetProperty("providerKey").GetString());
                    _reviewPeriod = item.GetProperty("effectiveFiscalPeriodId").GetGuid();
                    return Json(new { companyId = Company, targetAuthority = "external_provider", providerKey = "xero",
                        effectiveFiscalPeriodId = _reviewPeriod, effectiveFrom = _reviewPeriod == Second ? "2026-12-01" : "2026-11-01",
                        expectedCurrentVersion = 4, previewToken = $"preview-{_reviewPeriod}", isAllowed = true,
                        issues = Array.Empty<object>(), warnings = Array.Empty<object>() });
                }
                if (path.EndsWith("/change"))
                {
                    Assert.Equal(Second, item.GetProperty("effectiveFiscalPeriodId").GetGuid());
                    Assert.Equal($"preview-{Second}", item.GetProperty("previewToken").GetString());
                    Assert.Equal(4, item.GetProperty("expectedCurrentVersion").GetInt64());
                    State = 1;
                }
                else if (path.EndsWith("/cutover-validation"))
                {
                    Assert.Equal(HttpMethod.Put, request.Method);
                    Assert.True(item.GetProperty("trialBalanceReconciled").GetBoolean());
                    Assert.True(item.GetProperty("sourceMappingsReconciled").GetBoolean());
                    Assert.True(item.GetProperty("openingBalancesReconciled").GetBoolean());
                    Assert.Equal(1, item.GetProperty("expectedVersion").GetInt64());
                    State = 2;
                }
                else
                {
                    Assert.EndsWith("/complete", path);
                    Assert.Equal(2, item.GetProperty("expectedVersion").GetInt64());
                    State = 3;
                }
                return Authority();
            }
            return Json(new CurrentUserContextViewModel
            {
                ActiveCompany = new() { CompanyId = Company, CompanyName = "UK company", MembershipRole = "owner", Status = "active" },
                Memberships = [new() { CompanyId = Company, MembershipRole = "owner", Status = "active" }]
            });
        }

        private HttpResponseMessage Authority()
        {
            var period = new { id = _cutover, effectiveFrom = "2026-01-01", version = State,
                authority = State == 0 ? "internal_ledger" : State == 3 ? "external_provider" : "migration",
                providerKey = State == 0 ? null : "xero", authorityLabel = State == 0 ? "Virtual Company" : "Xero",
                openingBalancesReconciled = State >= 2, trialBalanceReconciled = State >= 2, sourceMappingsReconciled = State >= 2,
                validationSummary = State >= 2 ? "Reviewed opening bank balances, trial balance and customer mapping." : null, isCutoverReady = State == 2 };
            return Json(new { companyId = Company, currentPeriod = period, periods = new[] { period }, exports = Array.Empty<object>(),
                providers = new[] { new { providerKey = "xero", displayName = "Xero", isConnected = true } }, canChangeAuthority = true });
        }

        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }
}
