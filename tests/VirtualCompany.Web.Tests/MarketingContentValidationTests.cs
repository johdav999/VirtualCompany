using Bunit;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Web.Localization.Formatting;
using VirtualCompany.Web.Components.Marketing;
using VirtualCompany.Web.Features.Marketing;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class MarketingContentValidationTests
{
    [Fact]
    public void Saved_brief_can_be_edited_cancelled_and_saved_with_selectable_channels_and_languages()
    {
        using var context = new TestContext();
        context.Services.AddLocalization();
        context.Services.AddSingleton<ILocalDateTimeFormatter, LocalDateTimeFormatter>();
        context.Services.AddSingleton<INumberFormatter, NumberFormatter>();
        context.Services.AddSingleton<IMoneyFormatter, MoneyFormatter>();
        var first = new MarketingContentBriefViewModel(Guid.NewGuid(), null, null, "Launch", "Creative direction",
            "Buyers", "legacy-channel", "sv", "Clear", "Learn more", null, "approved", 3, [],
            MeasurableObjective: "Engagement", FunnelStage: "awareness");
        var second = first with { Id = Guid.NewGuid(), Title = "Next launch" };
        var dashboard = new MarketingDashboardViewModel(Guid.NewGuid(), DateTime.UtcNow, [], [], [], [], [], [], [], [], []) with { Content = [first, second] };
        var state = new MarketingContentState();
        var submits = 0;
        var panel = context.RenderComponent<MarketingContentWorkspace>(p => p.Add(x => x.ContentState, state)
            .Add(x => x.Dashboard, dashboard).Add(x => x.CreateContentAsync, () => submits++));
        Assert.Single(panel.FindAll(".marketing-content-list article"));
        Assert.Empty(panel.FindAll("form"));
        panel.FindAll("button").Single(b => b.TextContent.Contains("Edit brief")).Click();
        Assert.Equal(first.Id, state.EditingBriefId);
        Assert.Equal(3, state.EditingVersion);
        Assert.Contains("legacy-channel", panel.FindAll("select")[0].TextContent);
        Assert.Contains("Swedish (sv)", panel.FindAll("select")[1].TextContent);
        panel.FindAll("select")[0].Change("facebook");
        panel.FindAll("select")[1].Change("English");
        panel.FindAll("input").Single(x => x.GetAttribute("value") == "Buyers").Change("Business owners");
        panel.Find("form").Submit();
        Assert.Equal(1, submits);
        Assert.Equal("facebook", state.ContentForm.Channel);
        Assert.Equal("Business owners", state.ContentForm.Audience);
        Assert.Equal("legacy-channel", first.Channel);
        state.SaveError = "Save failed. Try again.";
        panel.Render();
        Assert.Contains("Save failed", panel.Markup);
        Assert.Equal("Business owners", state.ContentForm.Audience);
        panel.FindAll("button").Single(b => b.TextContent == "Cancel").Click();
        Assert.Null(state.EditingBriefId);
        Assert.Empty(panel.FindAll("form"));
        panel.FindAll(".brief-choice")[1].Click();
        Assert.Contains("Next launch", panel.Find(".brief-heading").TextContent);
    }

    [Theory]
    [InlineData("en-GB", "Purpose must be 2,000 characters or fewer", "Your briefs")]
    [InlineData("sv-SE", "Syftet får innehålla högst 2 000 tecken", "Dina briefar")]
    public void Long_purpose_keeps_form_and_text_and_can_be_corrected_without_reloading(
        string culture, string validation, string libraryTitle)
    {
        var originalCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            VerifyPurposeValidation(validation, libraryTitle);
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalCulture;
        }
    }

    private static void VerifyPurposeValidation(string validation, string libraryTitle)
    {
        using var context = new TestContext();
        context.Services.AddLocalization();
        context.Services.AddSingleton<ILocalDateTimeFormatter, LocalDateTimeFormatter>();
        context.Services.AddSingleton<INumberFormatter, NumberFormatter>();
        context.Services.AddSingleton<IMoneyFormatter, MoneyFormatter>();
        var state = new MarketingContentState();
        state.ContentForm.Title = "Test";
        state.ContentForm.Purpose = new string('a', 2639);
        state.ContentForm.Audience = "Test audience";
        state.ContentForm.CallToAction = "Learn more";
        var submits = 0;
        var dashboard = new MarketingDashboardViewModel(Guid.NewGuid(), DateTime.UtcNow, [], [], [], [], [], [], [], [], []);
        var panel = context.RenderComponent<MarketingContentWorkspace>(p => p
            .Add(x => x.ContentState, state).Add(x => x.Dashboard, dashboard)
            .Add(x => x.CreateContentAsync, () => submits++));
        panel.Find("form").Submit();
        Assert.Equal(0, submits);
        Assert.Contains(validation, panel.Find(".validation-message").TextContent);
        Assert.Equal(2639, state.ContentForm.Purpose.Length);
        Assert.Equal(libraryTitle, panel.Find(".content-library h3").TextContent);
        panel.Find("textarea").Change(new string('a', 2000));
        panel.Find("form").Submit();
        Assert.Equal(1, submits);
    }
}


