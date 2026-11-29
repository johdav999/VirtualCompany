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
    [InlineData("en-GB", "Save ticket settings", "Open tickets from new support questions")]
    [InlineData("sv-SE", "Spara ärendeinställningar", "Skapa ärenden från nya supportfrågor")]
    public void Settings_shows_scoped_choices_and_localized_setup_without_unsupported_plan_restrictions(string culture, string save, string intake)
    {
        var prior = CultureInfo.CurrentUICulture; CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            using var context = Context(_ => Task.FromResult(Json(Settings())));
            var cut = context.RenderComponent<SettingsPage>();
            cut.WaitForElement("#discord-support-channel"); Assert.Contains("# customer-support", cut.Markup); Assert.Contains("Support team", cut.Markup);
            Assert.Contains(save, cut.Markup); Assert.DoesNotContain("plan", cut.Markup, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(intake, cut.Find("label[for='discord-automatic-intake']").TextContent);
        }
        finally { CultureInfo.CurrentUICulture = prior; }
    }
    [Fact]
    public void Saving_automatic_intake_sends_setting_and_restores_saved_value()
    {
        ConfigureSupportDiscordRequest? saved = null;
        using var context = Context(async request =>
        {
            var settings = Settings();
            if (request.Method != HttpMethod.Post) return Json(settings);
            saved = await request.Content!.ReadFromJsonAsync<ConfigureSupportDiscordRequest>();
            return Json(settings with { Connection = settings.Connection! with { AutomaticIntakeEnabled = true } });
        });
        var cut = context.RenderComponent<SettingsPage>();
        Assert.False(cut.WaitForElement("#discord-automatic-intake").HasAttribute("checked"));
        cut.Find("#discord-automatic-intake").Change(true);
        cut.Find("form").Submit();
        cut.WaitForAssertion(() =>
        {
            Assert.True(saved?.AutomaticIntakeEnabled);
            Assert.Equal(2, saved?.Version);
            Assert.True(cut.Find("#discord-automatic-intake").HasAttribute("checked"));
        });
    }

    [Fact]
    public void Connect_forwards_channel_link_and_redirects_to_discord()
    {
        const string channelLink = "https://discord.com/channels/1574874110930980996/1574874182209110067";
        const string installLink = "https://discord.com/oauth2/authorize?state=controlled";
        SupportDiscordInstallationRequest? posted = null;
        using var context = Context(async request =>
        {
            if (request.Method != HttpMethod.Post) return Json(Settings() with { Connection = null });
            Assert.EndsWith("/discord/installation", request.RequestUri!.AbsolutePath);
            posted = await request.Content!.ReadFromJsonAsync<SupportDiscordInstallationRequest>();
            return Json(new SupportDiscordInstallLink(installLink));
        });

        var cut = context.RenderComponent<SettingsPage>();
        cut.WaitForElement("#discord-channel-link").Change(channelLink);
        cut.Find("form").Submit();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(channelLink, posted?.ChannelUrl);
            Assert.Equal(installLink, context.Services.GetRequiredService<NavigationManager>().Uri);
        });
    }

    [Fact]
    public void Cancelled_authorization_preserves_feedback_when_resolving_the_active_company()
    {
        using var context = Context(request => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/auth/me"
                ? Json(new CurrentUserContextViewModel { ActiveCompany = new() { CompanyId = Company } })
                : Json(Settings() with { Connection = null })));
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/settings/support-discord?discord=failed");
        var cut = context.RenderComponent<SettingsPage>();

        cut.WaitForAssertion(() =>
        {
            Assert.EndsWith($"/settings/support-discord?companyId={Company}&discord=failed", navigation.Uri);
            Assert.Contains("The Discord installation could not be confirmed", cut.Find("[role='alert']").TextContent);
        });
    }

    [Theory]
    [InlineData("en-GB", "Start monitoring", "Monitoring #magni-support")]
    [InlineData("sv-SE", "Starta bevakning", "Bevakar #magni-support")]
    public void Post_authorization_prefills_channel_and_starts_monitoring_without_a_discord_staff_role(
        string culture, string start, string monitoring)
    {
        var prior = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            var settings = AwaitingChannelConfirmation();
            ConfigureSupportDiscordRequest? saved = null;
            using var context = Context(async request =>
            {
                if (request.Method != HttpMethod.Post) return Json(settings);
                saved = await request.Content!.ReadFromJsonAsync<ConfigureSupportDiscordRequest>();
                return Json(settings with
                {
                    RequestedChannelId = null,
                    Connection = settings.Connection! with { Enabled = true, SupportChannelId = SavedChannel, AutomaticIntakeEnabled = true }
                });
            });

            var cut = context.RenderComponent<SettingsPage>();
            Assert.Equal(SavedChannel, cut.WaitForElement("#discord-support-channel").GetAttribute("value"));
            Assert.False(cut.Find("details.discord-staff").HasAttribute("open"));
            Assert.Equal(start, cut.Find("button[type='submit']").TextContent);
            Assert.Empty(cut.FindAll("[data-testid='discord-monitoring-status']"));
            Assert.Null(saved);
            cut.Find("form").Submit();

            cut.WaitForAssertion(() =>
            {
                Assert.Equal(new ConfigureSupportDiscordRequest(SavedChannel, null, 2, true), saved);
                Assert.Equal(monitoring, cut.Find("[data-testid='discord-monitoring-status']").TextContent.Trim());
            });
        }
        finally { CultureInfo.CurrentUICulture = prior; }
    }

    [Fact]
    public void Retry_after_permission_failure_keeps_draft_and_localizes_the_exact_channel_permission()
    {
        var prior = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("sv-SE");
        try
        {
            var settings = AwaitingChannelConfirmation();
            var requests = new List<ConfigureSupportDiscordRequest>();
            using var context = Context(async request =>
            {
                if (request.Method != HttpMethod.Post) return Json(settings);
                requests.Add((await request.Content!.ReadFromJsonAsync<ConfigureSupportDiscordRequest>())!);
                if (requests.Count > 1)
                    return Json(settings with { Connection = settings.Connection! with { Enabled = true, AutomaticIntakeEnabled = true, SupportChannelId = SavedChannel } });
                return new HttpResponseMessage(HttpStatusCode.Conflict)
                {
                    Content = JsonContent.Create(new
                    {
                        code = "discord_intake_read_permissions",
                        detail = "Provider validation failed.",
                        arguments = new { channel = "magni-support", scope = "channel", permissions = "read_message_history" }
                    })
                };
            });
            var cut = context.RenderComponent<SettingsPage>();
            cut.WaitForElement("#discord-support-channel");
            cut.Find("form").Submit();
            cut.WaitForAssertion(() =>
            {
                Assert.Equal("Kontrollera igen", cut.Find("button[type='submit']").TextContent);
                var alert = cut.Find("[role='alert']").TextContent;
                Assert.Contains("Läs meddelandehistorik", alert);
                Assert.Contains("magni-support", alert);
                Assert.Empty(cut.FindAll("[data-testid='discord-monitoring-status']"));
            });
            cut.Find("form").Submit();
            cut.WaitForAssertion(() =>
            {
                Assert.Equal(2, requests.Count);
                Assert.Equal(requests[0], requests[1]);
                Assert.Contains("Bevakar #magni-support", cut.Find("[data-testid='discord-monitoring-status']").TextContent);
            });
        }
        finally { CultureInfo.CurrentUICulture = prior; }
    }

    [Fact]
    public void Missing_linked_channel_can_be_rechecked_without_activating_monitoring()
    {
        var settings = AwaitingChannelConfirmation();
        using var context = Context(request =>
        {
            if (request.Method == HttpMethod.Post) Assert.EndsWith("/discord/refresh", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Json(request.Method == HttpMethod.Post
                ? settings : settings with { Channels = [], SuggestedChannelId = null }));
        });
        var cut = context.RenderComponent<SettingsPage>();
        var unavailable = cut.WaitForElement("[data-testid='discord-requested-channel-unavailable']");
        Assert.Contains(SavedChannel, unavailable.TextContent);
        unavailable.QuerySelector("button")!.Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("[data-testid='discord-requested-channel-unavailable']"));
            Assert.Equal(SavedChannel, cut.Find("#discord-support-channel").GetAttribute("value"));
            Assert.Empty(cut.FindAll("[data-testid='discord-monitoring-status']"));
        });
    }

    [Theory]
    [InlineData(null, SavedChannel)]
    [InlineData("connected", "100000000000000008")]
    public void Reauthorization_prefills_the_requested_channel_while_ordinary_load_keeps_the_saved_channel(string? callback, string expected)
    {
        const string suggestedChannel = "100000000000000008";
        var settings = Settings();
        using var context = Context(_ => Task.FromResult(Json(settings with
        {
            Channels = [.. settings.Channels, new(suggestedChannel, "magni-support")],
            RequestedChannelId = suggestedChannel,
            SuggestedChannelId = suggestedChannel
        })), callback);

        var cut = context.RenderComponent<SettingsPage>();
        Assert.Equal(expected, cut.WaitForElement("#discord-support-channel").GetAttribute("value"));
    }

    [Fact]
    public void Refresh_failure_stops_showing_monitoring_and_exposes_a_visible_retry()
    {
        var original = Settings();
        var active = original with { Connection = original.Connection! with { AutomaticIntakeEnabled = true } };
        var posts = 0;
        using var context = Context(request =>
        {
            if (request.Method != HttpMethod.Post || ++posts > 1) return Task.FromResult(Json(active));
            Assert.EndsWith("/discord/refresh", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = JsonContent.Create(new { code = "discord_intake_read_permissions" })
            });
        });
        var cut = context.RenderComponent<SettingsPage>();
        var status = cut.WaitForElement("[data-testid='discord-monitoring-status']");
        Assert.Contains("Monitoring #customer-support", status.TextContent);
        cut.Find(".discord-secondary button").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Monitoring needs attention", cut.Find("[data-testid='discord-monitoring-status']").TextContent);
            Assert.Equal("Check again", cut.Find("[role='alert'] button").TextContent);
        });
        cut.Find("[role='alert'] button").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, posts);
            Assert.Contains("Monitoring #customer-support", cut.Find("[data-testid='discord-monitoring-status']").TextContent);
        });
    }

    [Fact]
    public void Unavailable_setup_has_actionable_reason_and_disabled_connect()
    {
        using var context = Context(_ => Task.FromResult(Json(Settings() with { Available = false, UnavailableReason = "A platform administrator must configure Discord.", Connection = null })));
        var cut = context.RenderComponent<SettingsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Discord connections are unavailable right now", cut.Markup));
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
    private static TestContext Context(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle, string? callback = null)
    {
        var context = new TestContext().AddVirtualCompanyWebPresentationServices(); var http = new HttpClient(new Handler(handle)) { BaseAddress = new("https://example.test/") };
        context.Services.AddSingleton<IApiProblemMessageResolver, ApiProblemMessageResolver>();
        context.Services.AddSingleton(services => new SupportApiClient(http, problemResolver: services.GetRequiredService<IApiProblemMessageResolver>()));
        context.Services.AddSingleton(new OnboardingApiClient(http));
        var callbackQuery = callback is null ? "" : $"&discord={callback}";
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/settings/support-discord?companyId={Company}{callbackQuery}");
        return context;
    }
    private const string SavedChannel = "100000000000000002";
    private static SupportDiscordSettings Settings() => new(true, null, true, new(Guid.NewGuid(), "100000000000000001", "Controlled community", SavedChannel, "100000000000000003", true, true, 2, DateTime.UtcNow, null),
        [new(SavedChannel, "customer-support")], [new("100000000000000003", "Support team")]);
    private static SupportDiscordSettings AwaitingChannelConfirmation()
    {
        var settings = Settings();
        return settings with
        {
            Channels = [new(SavedChannel, "magni-support")],
            SuggestedChannelId = SavedChannel,
            RequestedChannelId = SavedChannel,
            Connection = settings.Connection! with { Enabled = false, SupportChannelId = null, StaffRoleId = null }
        };
    }
    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => handle(request); }
}
