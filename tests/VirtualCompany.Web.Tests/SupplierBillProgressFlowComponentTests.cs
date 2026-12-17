using System.Globalization;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Web.Components.Finance;
using VirtualCompany.Web.Localization.Formatting;

namespace VirtualCompany.Api.Tests;

public sealed class SupplierBillProgressFlowComponentTests
{
    [Fact]
    public void Flow_distinguishes_completed_current_and_upcoming_steps()
    {
        var progress = new SupplierBillProgressViewModel(
        [
            new("received", "Invoice received", "Invoice is available.", SupplierBillProgressStates.Completed, "Complete"),
            new("approval", "Payment approved", "A decision is required.", SupplierBillProgressStates.Current, "Action needed"),
            new("registered", "Payment registered", "Register after approval.", SupplierBillProgressStates.Upcoming, "Upcoming")
        ],
        "approval");

        using var context = CreateContext();
        var cut = context.RenderComponent<SupplierBillProgressFlow>(parameters => parameters
            .Add(component => component.Progress, progress)
            .Add(component => component.CurrentStepContent, builder => builder.AddMarkupContent(0, "<button>Approve payment</button>")));

        Assert.Contains("1 of 3 steps complete", cut.Markup);
        Assert.Contains("supplier-bill-progress__step--completed", cut.Markup);
        Assert.Contains("supplier-bill-progress__step--current", cut.Markup);
        Assert.Contains("supplier-bill-progress__step--upcoming", cut.Markup);
        Assert.Equal("step", cut.Find("[aria-current='step']").GetAttribute("aria-current"));
        Assert.Contains("Approve payment", cut.Find("[aria-current='step']").TextContent);
    }

    [Fact]
    public void Completed_steps_show_localized_actor_labels_and_link_to_their_identity()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("sv-SE");
            using var context = CreateContext();
            var progress = new SupplierBillProgressViewModel(
            [
                new("received", "First", "", SupplierBillProgressStates.Completed, "Klar", CompletionActor: new("system", "Fortnox")),
                new("reviewed", "Second", "", SupplierBillProgressStates.Completed, "Klar", CompletionActor: new("agent", "Laura")),
                new("approved", "Third", "", SupplierBillProgressStates.Completed, "Klar", CompletionActor: new("user", "Anna Andersson")),
                new("legacy", "Fourth", "", SupplierBillProgressStates.Completed, "Klar"),
                new("current", "Fifth", "", SupplierBillProgressStates.Current, "Åtgärd krävs", CompletionActor: new("user", "Pending"))
            ], "current");

            var cut = context.RenderComponent<SupplierBillProgressFlow>(parameters => parameters
                .Add(component => component.Progress, progress));

            var badges = cut.FindAll(".supplier-bill-progress__actor");
            Assert.Equal(3, badges.Count);
            AssertBadge(0, "System", "system", "Fortnox");
            AssertBadge(1, "AI-agent", "agent", "Laura");
            AssertBadge(2, "Användare", "user", "Anna Andersson");

            void AssertBadge(int index, string label, string icon, string name)
            {
                var badge = badges[index];
                Assert.Contains(label, badge.TextContent);
                Assert.Equal("0", badge.GetAttribute("tabindex"));
                Assert.NotNull(badge.QuerySelector($"svg.supplier-bill-progress__actor-icon--{icon}[aria-hidden='true']"));
                Assert.Equal("Klar", badge.NextElementSibling?.TextContent);
                var tooltip = cut.Find($"#{badge.GetAttribute("aria-describedby")}[role='tooltip']");
                Assert.Equal(name, tooltip.TextContent.Trim());
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void Flow_exposes_failed_step_as_the_current_recovery_point()
    {
        var progress = new SupplierBillProgressViewModel(
        [
            new("received", "Invoice received", "Invoice is available.", SupplierBillProgressStates.Completed, "Complete"),
            new("fortnox", "Sent to Fortnox", "Retry the provider action.", SupplierBillProgressStates.Failed, "Retry needed"),
            new("approval", "Payment approved", "Approval follows.", SupplierBillProgressStates.Upcoming, "Upcoming")
        ],
        "fortnox");

        using var context = CreateContext();
        var cut = context.RenderComponent<SupplierBillProgressFlow>(parameters => parameters
            .Add(component => component.Progress, progress));

        var current = cut.Find("[aria-current='step']");
        Assert.Contains("supplier-bill-progress__step--failed", current.GetAttribute("class"));
        Assert.Contains("Retry needed", current.TextContent);
        Assert.Contains("Payment approved", cut.Markup);
    }

    [Theory]
    [InlineData("sv-SE", "Fakturans framsteg", "1 av 2 steg klara")]
    [InlineData("en-GB", "Bill progress", "1 of 2 steps complete")]
    public void Progress_heading_and_count_follow_the_ui_culture(string culture, string heading, string count)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            using var context = CreateContext();
            var progress = new SupplierBillProgressViewModel(
            [
                new("received", "First", "", SupplierBillProgressStates.Completed, ""),
                new("approval", "Second", "", SupplierBillProgressStates.Current, "")
            ], "approval");

            var cut = context.RenderComponent<SupplierBillProgressFlow>(parameters => parameters
                .Add(component => component.Progress, progress));

            Assert.Equal(heading, cut.Find("h3").TextContent);
            Assert.Equal(count, cut.Find(".supplier-bill-progress__summary").TextContent.Trim());
            Assert.Equal("step", cut.Find("[aria-current]").GetAttribute("aria-current"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static TestContext CreateContext()
    {
        var context = new TestContext();
        context.Services.AddLocalization();
        var presentationContext = new CompanyPresentationContext();
        presentationContext.SetFormattingCulture("en-US");
        context.Services.AddSingleton<ICompanyPresentationContext>(presentationContext);
        context.Services.AddSingleton<ILocalDateTimeFormatter, LocalDateTimeFormatter>();
        context.Services.AddSingleton<INumberFormatter, NumberFormatter>();
        context.Services.AddSingleton<IMoneyFormatter, MoneyFormatter>();
        return context;
    }
}
