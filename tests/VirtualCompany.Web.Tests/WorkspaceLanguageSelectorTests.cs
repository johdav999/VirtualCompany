using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Layout;
using VirtualCompany.Web.Localization;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class WorkspaceLanguageSelectorTests
{
    [Fact]
    public void Selector_submits_the_current_route_and_identifies_the_active_culture()
    {
        var previousCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-GB");
            using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
            const string currentPath = "/finance/supplier-bills?companyId=sample#bill-details";
            context.Services.GetRequiredService<NavigationManager>().NavigateTo(currentPath);
            var page = context.RenderComponent<WorkspaceLanguageSelector>();

            Assert.Equal(SupportedWebCultures.All.Select(culture => culture.Name),
                page.FindAll("button[name=culture]").Select(option => option.GetAttribute("value")));
            Assert.Equal("en-GB", page.Find("button[aria-current=true]").GetAttribute("value"));
            Assert.Equal(currentPath, page.Find("input[name=returnUrl]").GetAttribute("value"));
            Assert.Equal("true", page.Find("input[name=savePreference]").GetAttribute("value"));
            Assert.Equal("/localization/apply", page.Find("form").GetAttribute("action"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousCulture;
        }
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public async Task Language_change_preserves_the_format_and_confirms_a_timed_out_write(
        bool responseTimesOut, bool persisted, bool expected)
    {
        using var preferences = new PreferencesHandler(responseTimesOut, persisted);
        using var http = new HttpClient(preferences) { BaseAddress = new("http://localhost/") };
        var client = new OnboardingApiClient(http);

        Assert.Equal(expected, await client.UpdateInterfaceLanguageAsync("sv-SE"));

        var update = Assert.Single(preferences.SavedRequests);
        Assert.Equal("sv-SE", update.UiCulture);
        Assert.Equal("fr-FR", update.FormattingCulture);
        Assert.Equal(responseTimesOut ? 2 : 1, preferences.ReadCount);
    }

    private sealed class PreferencesHandler(bool responseTimesOut, bool persisted) : HttpMessageHandler
    {
        public List<UpdateUserPreferenceRequest> SavedRequests { get; } = [];
        public int ReadCount { get; private set; }
        private string uiCulture = "en-GB";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/auth/preferences", request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Get)
            {
                ReadCount++;
                return new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new UserPreferenceViewModel { UiCulture = uiCulture, FormattingCulture = "fr-FR" })
                };
            }

            Assert.Equal(HttpMethod.Put, request.Method);
            var update = await request.Content!.ReadFromJsonAsync<UpdateUserPreferenceRequest>(cancellationToken);
            Assert.NotNull(update);
            SavedRequests.Add(update);
            if (persisted)
                uiCulture = update.UiCulture;
            if (responseTimesOut)
                throw new TaskCanceledException("Simulated response timeout.");
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new UserPreferenceViewModel { UiCulture = update.UiCulture, FormattingCulture = update.FormattingCulture })
            };
        }
    }
}
