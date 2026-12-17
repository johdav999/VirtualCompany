using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Pages.Finance;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class SupplierSubscriptionDeepLinkTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_supplier_subscription_link_never_substitutes_another_agreement(bool found)
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var company = Guid.NewGuid();
        var requested = Guid.NewGuid();
        var first = Guid.NewGuid();
        var reads = new List<string>();
        var membership = new CurrentUserContextViewModel
        {
            ActiveCompany = new() { CompanyId = company, CompanyName = "Company", MembershipRole = "owner", Status = "active" },
            Memberships = [new() { CompanyId = company, CompanyName = "Company", MembershipRole = "owner", Status = "active" }]
        };
        var register = $"/internal/companies/{company:D}/finance/supplier-subscriptions";
        var http = new HttpClient(new Stub(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/auth/me") return Reply(membership);
            Assert.StartsWith($"/internal/companies/{company:D}/finance/", path, StringComparison.Ordinal);
            if (path == register) return Reply(new[] { Agreement(first, "Listed agreement") });
            if (path.StartsWith(register + "/", StringComparison.Ordinal))
            {
                reads.Add(path);
                return found ? Reply(Agreement(requested, "Linked agreement")) : new(HttpStatusCode.NotFound);
            }
            return Reply(Array.Empty<object>());
        })) { BaseAddress = new("http://localhost/") };
        context.Services.AddSingleton(new FinanceApiClient(new CompanyApiTransport(http)));
        context.Services.AddSingleton(new OnboardingApiClient(http));
        context.Services.AddSingleton<FinanceAccessResolver>();
        context.Services.AddLogging();
        context.Services.GetRequiredService<NavigationManager>()
            .NavigateTo($"/finance/supplier-subscriptions?companyId={company:D}&subscriptionId={requested:D}");
        var page = context.RenderComponent<SupplierSubscriptionsPage>(parameters => parameters.Add(item => item.CompanyId, company));

        page.WaitForAssertion(() =>
        {
            Assert.Equal($"{register}/{requested:D}", Assert.Single(reads));
            var details = page.Find(".subscription-detail-panel");
            Assert.DoesNotContain("Listed agreement", details.TextContent);
            Assert.Contains(found ? "Linked agreement" : "Subscription unavailable", details.TextContent, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static object Agreement(Guid id, string name) => new
    {
        Id = id, Name = name, SupplierName = "Supplier", Currency = "SEK", ExpectedAmount = 100m, Status = "active",
        Health = "upcoming", Cadence = "monthly", NextExpectedBillDateUtc = new DateTime(2026, 12, 31),
        Matches = Array.Empty<object>()
    };

    private static HttpResponseMessage Reply(object value) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
