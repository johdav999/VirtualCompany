using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Shared.Contracts.Marketing;
using VirtualCompany.Web.Components.Marketing;
using VirtualCompany.Web.Localization.Formatting;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class MarketingPublishingCalendarTests
{
    [Fact]
    public void Autumn_clock_change_requires_an_explicit_offset_and_spring_gap_is_invalid()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");
        var autumn = new DateTime(2026, 10, 25, 2, 30, 0);
        Assert.Null(MarketingCalendarWorkspace.ResolveTime(autumn, zone, null));
        var early = MarketingCalendarWorkspace.ResolveTime(autumn, zone, 120);
        var late = MarketingCalendarWorkspace.ResolveTime(autumn, zone, 60);
        Assert.Equal(TimeSpan.FromHours(1), late!.Value - early!.Value);
        Assert.Null(MarketingCalendarWorkspace.ResolveTime(new DateTime(2026, 3, 29, 2, 30, 0), zone, 60));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Week_previews_real_content_and_reserves_scheduling_for_managers(bool canManage)
    {
        using var context = new TestContext();
        context.Services.AddLocalization();
        context.Services.AddSingleton<ILocalDateTimeFormatter, LocalDateTimeFormatter>();
        context.Services.AddSingleton<INumberFormatter, NumberFormatter>();
        context.Services.AddSingleton<IMoneyFormatter, MoneyFormatter>();
        var company = Guid.NewGuid();
        var campaign = Guid.NewGuid();
        var monday = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(14));
        monday = monday.AddDays(-(((int)monday.DayOfWeek + 6) % 7));
        var fixture = new PublishingCalendarWeek(monday, "Europe/Stockholm", false,
            [new(Guid.NewGuid(), campaign, null, "Winter launch", "LinkedIn", "Studio page", "The invitation approved for publication.",
                "publish_post", monday.ToDateTime(new TimeOnly(11, 0), DateTimeKind.Utc), "ambiguous", null, 2, false, null)], [], [], [], canManage);
        context.Services.AddSingleton(new MarketingApiClient(new CalendarTransport(company, campaign, fixture), false));
        var view = context.RenderComponent<MarketingCalendarWorkspace>(p => p.Add(x => x.CompanyId, company)
            .Add(x => x.CampaignId, campaign).Add(x => x.WithCompany, path => path));
        Assert.Equal(7, view.FindAll(".week-day").Count);
        Assert.Equal(canManage, view.FindAll(".add-slot").Any());
        view.Find(".post-card").Click();
        Assert.Contains("The invitation approved for publication.", view.Find(".post-preview").TextContent);
        Assert.Contains("Studio page", view.Find(".post-preview").TextContent);
        Assert.DoesNotContain("Change publishing time", view.Find(".post-preview").TextContent);
        Assert.Contains("section=Channels", view.Find(".post-actions a").GetAttribute("href"));
        if (canManage)
        {
            view.Find(".add-slot").Click();
            Assert.Contains("section=Channels", view.Find(".calendar-editor").InnerHtml);
            Assert.Contains("section=Content", view.Find(".calendar-editor").InnerHtml);
            Assert.True(view.Find(".calendar-editor button[type=submit]").HasAttribute("disabled"));
        }
    }

    private sealed class CalendarTransport(Guid company, Guid campaign, PublishingCalendarWeek fixture) : ICompanyApiTransport
    {
        public Uri? BaseAddress => new("https://fixture.invalid");
        public Task<HttpResponseMessage> SendAsync(Guid companyId, HttpMethod method, string uri, HttpContent? content, CancellationToken ct)
        {
            Assert.Equal(company, companyId);
            Assert.Equal(HttpMethod.Get, method);
            Assert.Contains($"campaignId={campaign:D}", uri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(fixture) });
        }
    }
}
