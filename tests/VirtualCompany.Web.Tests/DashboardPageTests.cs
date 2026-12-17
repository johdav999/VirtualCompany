using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Web.Pages;
using VirtualCompany.Web.Services;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed class DashboardPageTests
{
    [Fact]
    public void Dashboard_renders_current_action_first_workspace_through_typed_client()
    {
        var companyId = Guid.Parse("4c5cfd22-87fd-4214-b579-fc9e7554ab72");
        using var context = CreateContext(companyId);

        context.Services.GetRequiredService<NavigationManager>()
            .NavigateTo($"/dashboard?companyId={companyId:D}");

        var cut = context.RenderComponent<Dashboard>();

        cut.WaitForAssertion(() =>
        {
            cut.Find("[data-testid='today-workspace']");
            Assert.Contains("Contoso Labs", cut.Markup);
            Assert.Single(cut.FindAll("[data-testid='today-priority']"));
            Assert.Contains("returnUrl=", cut.Find("[data-testid='today-priority'] .dashboard-priority__action").GetAttribute("href"));
        });
        Assert.True(cut.Markup.IndexOf("today-situation-title", StringComparison.Ordinal) <
                    cut.Markup.IndexOf("data-testid=\"dashboard-priorities\"", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, "owner", true)]
    [InlineData(false, "owner", false)]
    [InlineData(true, "admin", false)]
    public void Today_offers_company_setup_only_when_the_owner_can_finish_it(
        bool setupIncomplete, string membershipRole, bool showsSetup)
    {
        var companyId = Guid.NewGuid();
        using var context = CreateContext(companyId, setupIncomplete, membershipRole);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/dashboard?companyId={companyId:D}&lens=company");

        var cut = context.RenderComponent<Dashboard>();
        cut.WaitForElement("[data-testid='today-workspace']");

        var notices = cut.FindAll("[data-testid='today-company-setup']");
        if (showsSetup)
        {
            var notice = Assert.Single(notices);
            Assert.Contains("Finish company setup", notice.TextContent);
            Assert.Equal($"/onboarding?companyId={companyId:D}",
                cut.Find("[data-testid='today-company-setup'] a").GetAttribute("href"));
        }
        else
        {
            Assert.Empty(notices);
        }
    }

    [Theory]
    [InlineData("week")]
    [InlineData("month")]
    [InlineData("quarter")]
    public void Automatic_setup_redirect_keeps_the_selected_company(string period)
    {
        var companyId = Guid.NewGuid();
        using var context = CreateContext(companyId, setupIncomplete: true, otherCompanyInitiallyActive: true);
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo($"/dashboard?companyId={companyId:D}&period={period}");

        var cut = context.RenderComponent<Dashboard>();

        cut.WaitForAssertion(() => Assert.Equal($"/onboarding?companyId={companyId:D}", new Uri(navigation.Uri).PathAndQuery));
    }

    [Fact]
    public void Unscoped_dashboard_resume_redirect_keeps_the_active_company()
    {
        var companyId = Guid.NewGuid();
        using var context = CreateContext(companyId, setupIncomplete: true);
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/dashboard");

        var cut = context.RenderComponent<Dashboard>();

        cut.WaitForAssertion(() => Assert.Equal($"/onboarding?companyId={companyId:D}", new Uri(navigation.Uri).PathAndQuery));
    }

    private static TestContext CreateContext(Guid companyId, bool setupIncomplete = false,
        string membershipRole = "owner", bool otherCompanyInitiallyActive = false)
    {
        var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.Services.AddLogging();
        context.Services.AddScoped<IDashboardInteractionService, DashboardInteractionService>();
        var otherCompanyId = Guid.NewGuid();
        var activeCompanyId = otherCompanyInitiallyActive ? otherCompanyId : companyId;

        var onboardingHttpClient = new HttpClient(new AsyncStubHttpMessageHandler(async request =>
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (path == "/api/auth/select-company")
            {
                var selection = await request.Content!.ReadFromJsonAsync<SelectCompanyRequest>();
                Assert.Equal(companyId, selection!.CompanyId);
                activeCompanyId = selection.CompanyId;
                return CreateJsonResponse(new CompanySelectionViewModel { CompanyId = companyId });
            }

            return path switch
            {
                "/api/auth/me" => CreateJsonResponse(new CurrentUserContextViewModel
                {
                    User = new CurrentUserViewModel
                    {
                        Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
                        Email = "founder@example.com",
                        DisplayName = "Founder",
                        AuthProvider = "dev-header",
                        AuthSubject = "founder"
                    },
                    ActiveCompany = new() { CompanyId = activeCompanyId, CompanyName = "Contoso Labs", Status = "active" },
                    Memberships =
                    [
                        new CompanyMembershipViewModel
                        {
                            MembershipId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
                            CompanyId = companyId,
                            CompanyName = "Contoso Labs",
                            MembershipRole = membershipRole,
                            Status = "active"
                        },
                        new() { CompanyId = otherCompanyId, MembershipRole = "owner", Status = "active" }
                    ]
                }),
                var candidate when candidate == $"/api/companies/{companyId:D}/workspace/today" => CreateJsonResponse(new TodayWorkspaceViewModel(
                    companyId, new("Contoso Labs", "Today", "Your work"), "company",
                    [new("company", "Company", true, "Active membership")],
                    new("Current work", "Source-linked work", DateTime.UtcNow, "current", true),
                    [new("priority", 1, "company", "Review work", "Deadline approaching", "Owner", null, "Open record",
                        DateTime.UtcNow, "current", "work_task", null, "/work?tab=tasks", false, null, true, 1m)],
                    [], null, null, null, null, [], [], DateTime.UtcNow, null, false, [])),
                "/api/onboarding/progress" when request.RequestUri?.Query == $"?companyId={companyId:D}" && setupIncomplete =>
                    CreateJsonResponse(new OnboardingProgressViewModel { CompanyId = companyId, Status = "in_progress", CanResume = true }),
                var candidate when candidate == $"/api/companies/{companyId:D}/access" => CreateJsonResponse(new CompanyAccessViewModel
                {
                    CompanyId = companyId,
                    CompanyName = "Contoso Labs",
                    MembershipRole = membershipRole,
                    Status = "active"
                }),
                var candidate when candidate == $"/api/companies/{companyId:D}/dashboard-entry" => CreateJsonResponse(new CompanyDashboardEntryViewModel
                {
                    CompanyId = companyId,
                    CompanyName = "Contoso Labs",
                    RequiresOnboarding = setupIncomplete,
                    ShowStarterGuidance = false
                }),
                var candidate when candidate == $"/api/companies/{companyId:D}/briefings/latest" => CreateJsonResponse(new DashboardBriefingCardViewModel()),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        }))
        {
            BaseAddress = new Uri("http://localhost/")
        };

        context.Services.AddSingleton(new OnboardingApiClient(onboardingHttpClient));
        var transport = new CompanyApiTransport(onboardingHttpClient);
        context.Services.AddSingleton<ITodayWorkspaceApiClient>(new TodayWorkspaceApiClient(transport, false));
        context.Services.AddSingleton<IMonthlyWorkspaceApiClient>(new MonthlyWorkspaceApiClient(transport, false));
        return context;
    }

    private static HttpResponseMessage CreateJsonResponse<T>(T payload) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(payload)
        };

    private sealed class AsyncStubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;

        public AsyncStubHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _handler(request);
    }
}
