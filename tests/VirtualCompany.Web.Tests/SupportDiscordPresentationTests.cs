using System.Net;
using System.Net.Http.Json;
using System.Globalization;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Shared.Contracts.Support;
using VirtualCompany.Web.Components.Support;
using VirtualCompany.Web.Services;
using SettingsPage = VirtualCompany.Web.Pages.Support.SupportDiscordSettings;

namespace VirtualCompany.Web.Tests;

public sealed class SupportDiscordPresentationTests
{
    private static readonly Guid Company = Guid.NewGuid(), Other = Guid.NewGuid(), Case = Guid.NewGuid();
    [Theory]
    [InlineData("en-GB", "Save ticket settings")] [InlineData("sv-SE", "Spara ärendeinställningar")]
    public void Settings_shows_scoped_choices_and_localized_setup_without_unsupported_plan_restrictions(string culture, string save)
    {
        var prior = CultureInfo.CurrentUICulture; CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            using var context = Context(_ => Task.FromResult(Json(Settings())));
            var cut = context.RenderComponent<SettingsPage>();
            cut.WaitForElement("#discord-support-channel"); Assert.Contains("# customer-support", cut.Markup); Assert.Contains("Support team", cut.Markup);
            Assert.Contains(save, cut.Markup); Assert.DoesNotContain("plan", cut.Markup, StringComparison.OrdinalIgnoreCase);
        }
        finally { CultureInfo.CurrentUICulture = prior; }
    }
    [Fact]
    public void Unavailable_setup_has_actionable_reason_and_disabled_connect()
    {
        using var context = Context(_ => Task.FromResult(Json(Settings() with { Available = false, UnavailableReason = "A platform administrator must configure Discord.", Connection = null })));
        var cut = context.RenderComponent<SettingsPage>();
        cut.WaitForAssertion(() => Assert.Contains("platform administrator", cut.Markup));
        Assert.True(cut.FindAll("button").Single(x => x.TextContent == "Connect Discord").HasAttribute("disabled"));
    }
    [Fact]
    public async Task Saving_failure_keeps_selections_and_late_company_response_cannot_replace_new_scope()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0;
        using var context = Context(request =>
        {
            calls++; var company = request.Headers.GetValues("X-Company-Id").Single();
            if (request.Method == HttpMethod.Post) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict) { Content = JsonContent.Create(new { detail = "Reload the current connection before saving." }) });
            return company == Other.ToString() ? pending.Task : Task.FromResult(Json(Settings()));
        });
        var cut = context.RenderComponent<SettingsPage>(); cut.WaitForElement("#discord-support-channel");
        cut.Find("#discord-support-channel").Change("100000000000000002"); cut.Find("#discord-staff-role").Change("100000000000000003"); cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains("Reload the current connection", cut.Markup)); Assert.Equal("100000000000000002", cut.Find("#discord-support-channel").GetAttribute("value"));
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        await cut.InvokeAsync(() => navigation.NavigateTo($"/settings/support-discord?companyId={Other}"));
        await cut.InvokeAsync(() => navigation.NavigateTo($"/settings/support-discord?companyId={Company}"));
        pending.SetResult(Json(Settings() with { Connection = Settings().Connection! with { GuildName = "STALE PRIVATE COMPANY" } }));
        await cut.InvokeAsync(() => Task.CompletedTask); cut.WaitForAssertion(() => Assert.Contains("Controlled community", cut.Markup)); Assert.DoesNotContain("STALE PRIVATE COMPANY", cut.Markup);
    }
    [Fact]
    public void Case_panel_reconciles_existing_delivery_and_never_offers_send_again()
    {
        var posts = 0; var ticket = new SupportDiscordTicketDto(Guid.NewGuid(), Case, "ready", "https://discord.com/channels/1/2", null, "reconciliation_required", "Discord did not confirm the reply.", false, true);
        using var context = Context(request =>
        {
            Assert.Equal(Company.ToString(), request.Headers.GetValues("X-Company-Id").Single());
            if (request.Method == HttpMethod.Post) { posts++; ticket = ticket with { DeliveryState = "sent", DeliveryFailure = null, CanReconcile = false }; }
            return Task.FromResult(Json(ticket));
        });
        var cut = context.RenderComponent<SupportDiscordCasePanel>(p => p.Add(x => x.CompanyId, Company).Add(x => x.CaseId, Case));
        cut.WaitForAssertion(() => Assert.Contains("Discord did not confirm", cut.Markup));
        cut.FindAll("button").Single(x => x.TextContent.Contains("Check the original Discord outcome")).Click();
        cut.WaitForAssertion(() => Assert.Equal(1, posts)); Assert.DoesNotContain("Send again", cut.Markup); Assert.DoesNotContain("Discord did not confirm", cut.Markup);
    }
    private static TestContext Context(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle)
    {
        var context = new TestContext().AddVirtualCompanyWebPresentationServices(); var http = new HttpClient(new Handler(handle)) { BaseAddress = new("https://example.test/") };
        context.Services.AddSingleton(new SupportApiClient(http)); context.Services.AddSingleton(new OnboardingApiClient(http));
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/settings/support-discord?companyId={Company}");
        return context;
    }
    private static SupportDiscordSettings Settings() => new(true, null, true, new(Guid.NewGuid(), "100000000000000001", "Controlled community", "100000000000000002", "100000000000000003", true, true, 2, DateTime.UtcNow, null),
        [new("100000000000000002", "customer-support")], [new("100000000000000003", "Support team")]);
    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => handle(request); }
}
