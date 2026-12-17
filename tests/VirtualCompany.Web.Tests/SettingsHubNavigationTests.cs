using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Pages;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class SettingsHubNavigationTests
{
    private static readonly Guid Company = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public void Unscoped_settings_still_redirects_to_active_company()
    {
        using var context = Context(new Handler());
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/settings");
        var cut = context.RenderComponent<SettingsHub>();
        cut.WaitForAssertion(() => Assert.Equal($"/settings?companyId={Company:D}", new Uri(navigation.Uri).PathAndQuery));
    }

    [Fact]
    public void Settings_opens_the_setup_guide_for_the_selected_company()
    {
        using var context = Context(new Handler());
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo($"/settings?companyId={Company:D}");

        var cut = context.RenderComponent<SettingsHub>();

        var link = cut.WaitForElement($"a[href='/onboarding?companyId={Company:D}']");
        Assert.Equal("Open setup guide", link.TextContent.Trim());
    }

    [Fact]
    public async Task Departing_settings_does_not_redirect_over_create_company_link()
    {
        var handler = new Handler();
        using var context = Context(handler);
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo($"/settings?companyId={Company:D}");
        var cut = context.RenderComponent<SettingsHub>();
        cut.WaitForElement("a[href='/test-companies/new']");
        var initialCalls = handler.Calls;
        await cut.InvokeAsync(() => navigation.NavigateTo(cut.Find("a[href='/test-companies/new']").GetAttribute("href")!));
        await cut.InvokeAsync(() => Task.CompletedTask);
        Assert.Equal("/test-companies/new", new Uri(navigation.Uri).PathAndQuery);
        Assert.Equal(initialCalls, handler.Calls);
    }

    [Fact]
    public async Task Late_settings_response_cannot_pull_user_back_from_creation()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler();
        handler.Response = () => handler.Calls == 1 ? pending.Task : Task.FromResult(Handler.UserContext());
        using var context = Context(handler);
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/settings");
        var cut = context.RenderComponent<SettingsHub>();
        await cut.InvokeAsync(() => navigation.NavigateTo("/test-companies/new"));
        var renders = cut.RenderCount;
        pending.SetResult(Handler.UserContext());
        await cut.InvokeAsync(() => Task.CompletedTask);
        cut.WaitForState(() => cut.RenderCount > renders);
        cut.WaitForAssertion(() => Assert.Equal("/test-companies/new", new Uri(navigation.Uri).PathAndQuery));
    }

    private static TestContext Context(Handler handler)
    {
        var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var http = new HttpClient(handler) { BaseAddress = new("https://example.test") };
        context.Services.AddSingleton(new OnboardingApiClient(http));
        return context;
    }

    private sealed class Handler : HttpMessageHandler
    {
        public int Calls;
        public Func<Task<HttpResponseMessage>> Response = () => Task.FromResult(UserContext());
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("/api/auth/me", request.RequestUri!.AbsolutePath);
            Calls++;
            return Response();
        }

        public static HttpResponseMessage UserContext() => new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new CurrentUserContextViewModel
            {
                User = new() { Id = Guid.Parse("22222222-2222-2222-2222-222222222222") },
                ActiveCompany = new() { CompanyId = Company },
                Memberships = [new() { CompanyId = Company, CompanyName = "VC", MembershipRole = "owner", Status = "active" }]
            })
        };
    }
}
