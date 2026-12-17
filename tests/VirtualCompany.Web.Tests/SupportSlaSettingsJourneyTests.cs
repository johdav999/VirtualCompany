using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Components.GuidedWork;
using VirtualCompany.Web.Pages.Support;
using VirtualCompany.Web.Services;
using CustomerAgreement = VirtualCompany.Application.Support.SupportCustomerTierDto;

namespace VirtualCompany.Web.Tests;

public sealed class SupportSlaSettingsJourneyTests
{
    [Fact]
    public void Owner_can_find_a_customer_and_assign_a_configured_tier()
    {
        var company = Guid.NewGuid();
        var customer = Guid.NewGuid();
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.ComponentFactories.AddStub<GuidedWorkshopLaunch>();
        context.Services.AddSingleton(new OnboardingApiClient(new HttpClient { BaseAddress = new("http://localhost/") }, useOfflineMode: true));
        var handler = new AgreementHandler(company, customer);
        context.Services.AddSingleton(new SupportApiClient(new HttpClient(handler) { BaseAddress = new("http://localhost/") }));
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/support/settings/sla?companyId={company:D}");
        var page = context.RenderComponent<SupportSlaSettings>();
        page.WaitForAssertion(() => Assert.Contains("Premium", page.Markup));
        Assert.NotEmpty(page.Find("#sla-next-response").GetAttribute("value")!);
        page.Find("#sla-customer-search").Input("North");
        page.Find("details form").Submit();
        page.WaitForAssertion(() => Assert.Contains("North Clinic", page.Find("#sla-customer-choice").TextContent));
        page.Find("#sla-customer-choice").Change(customer.ToString());
        page.Find("#sla-agreement-tier").Change("Premium");
        page.Find("details button.btn-outline-primary").Click();
        page.WaitForAssertion(() => Assert.Contains("Agreement saved", page.Markup));
        Assert.True(handler.Saved);
    }

    private sealed class AgreementHandler(Guid company, Guid customer) : HttpMessageHandler
    {
        public bool Saved { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(company.ToString("D"), request.Headers.GetValues("X-Company-Id").Single());
            var path = request.RequestUri!.AbsolutePath;
            object response;
            if (path.EndsWith("/policies"))
                response = new[] { new VirtualCompany.Application.Support.SupportSlaPolicyDto(Guid.NewGuid(), "Premium", "billing", "Billing",
                    "high", "High", "Premium", 30, 180, true, DateTime.UtcNow, NextResponseMinutes: 45) };
            else if (path.EndsWith("/calendar"))
                response = new VirtualCompany.Application.Support.SupportBusinessCalendarDto("UTC", new(8, 0), new(17, 0), [DayOfWeek.Monday], []);
            else if (path.EndsWith("/customers"))
                response = new[] { new CustomerAgreement(customer, "North Clinic", null) };
            else
            {
                Assert.EndsWith($"/customers/{customer:D}/tier", path);
                Assert.Equal(HttpMethod.Put, request.Method);
                var value = await request.Content!.ReadFromJsonAsync<VirtualCompany.Application.Support.SetSupportCustomerTierRequest>(cancellationToken: ct);
                Assert.Equal("Premium", value!.Tier);
                Saved = true;
                response = new CustomerAgreement(customer, "North Clinic", value.Tier);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(response) };
        }
    }
}
