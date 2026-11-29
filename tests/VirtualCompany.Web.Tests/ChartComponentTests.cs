using Bunit;
using System.Globalization;
using VirtualCompany.Api.Tests;
using VirtualCompany.Shared.Charts;
using VirtualCompany.Shared.Reporting;
using VirtualCompany.Web.Components.Charts;
using VirtualCompany.Web.Components.Finance;

namespace VirtualCompany.Web.Tests;

public sealed class ChartComponentTests
{
    [Fact]
    public void Exact_values_missing_values_and_labels_remain_accessible_without_javascript()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.JSInterop.SetupModule("./js/charts/chart-host.mjs").Mode = JSRuntimeMode.Loose;
        var component = context.RenderComponent<ReportChart>(p => p.Add(x => x.Chart, Definition()));
        Assert.Equal("View chart data", component.Find("summary").TextContent);
        Assert.Contains(12.50m.ToString("N2", CultureInfo.CurrentCulture), component.Find("table").TextContent);
        Assert.Contains("Not available", component.Find("table").TextContent);
        Assert.Contains("SEK", component.Find("table").TextContent);
        Assert.Empty(component.FindAll("img"));
        Assert.Contains("&lt;script&gt;", component.Markup);
    }

    [Fact]
    public void Empty_chart_displays_explicit_state_and_no_plot()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.JSInterop.SetupModule("./js/charts/chart-host.mjs").Mode = JSRuntimeMode.Loose;
        var component = context.RenderComponent<ReportChart>(p => p.Add(x => x.Chart, Definition() with { Series = [new("empty", "Actual", [])] }));
        Assert.Contains("No chart data for this period.", component.Markup);
        Assert.Empty(component.FindAll("[role=img]"));
    }

    [Fact]
    public void Changing_report_removes_previous_values_and_chart_element()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.JSInterop.SetupModule("./js/charts/chart-host.mjs").Mode = JSRuntimeMode.Loose;
        var component = context.RenderComponent<ReportChart>(p => p.Add(x => x.Chart, Definition()));
        component.SetParametersAndRender(p => p.Add(x => x.Chart, Definition() with { Title = "Another company", Series = [new("empty", "Actual", [])] }));
        Assert.DoesNotContain(12.50m.ToString("N2", CultureInfo.CurrentCulture), component.Markup);
        Assert.Empty(component.FindAll("[role=img]"));
        Assert.Contains("Another company", component.Markup);
    }

    [Fact]
    public void Blocked_report_never_plots_retained_charts()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var result = new ReportResult("test", "Report", DateTime.UtcNow, "Posted", "1", new(new Dictionary<string, string>()), [], [], [new("missing", "Source data is incomplete.")], [], Charts: [Definition()]);
        var component = context.RenderComponent<ReportResultView>(p => p.Add(x => x.Result, result));
        Assert.Empty(component.FindComponents<ReportChart>());
        Assert.Contains("Source data is incomplete.", component.Markup);
    }

    private static ChartDefinition Definition() => new("chart", "Revenue", ChartKinds.Bar, [new("actual", "Actual", [new("first", "<script>", 12.50m), new("missing", "Missing", null)])], Currency: "SEK");
}
