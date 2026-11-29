using System.Net;
using System.Net.Http.Json;
using System.Globalization;
using Bunit;
using VirtualCompany.Api.Tests;
using VirtualCompany.Shared.Reporting;
using VirtualCompany.Web.Components.Finance;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class ReportingWorkspaceTests
{
    [Fact]
    public async Task Client_preserves_run_company_and_rejects_foreign_results()
    {
        var company = Guid.NewGuid();
        var id = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var transport = new TestTransport((_, _, _) => Json(Run(foreign, id)));
        var client = new ReportingApiClient(transport);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.RunAsync(company, id, default));
        Assert.Equal(company, transport.Company);
        Assert.Equal($"internal/companies/{company:D}/reports/runs/{id:D}", transport.Uri);
        await Assert.ThrowsAsync<ArgumentException>(() => client.CatalogAsync(Guid.Empty, default));
    }

    [Fact]
    public async Task Download_keeps_binary_content_and_media_type()
    {
        var bytes = new byte[] { 0x50, 0x4b, 3, 4, 255, 0 };
        var transport = new TestTransport((_, _, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            response.Content.Headers.ContentType = new("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            response.Content.Headers.ContentDisposition = new("attachment") { FileNameStar = "Monthly report.xlsx" };
            return response;
        });
        var result = await new ReportingApiClient(transport).DownloadAsync(Guid.NewGuid(), Guid.NewGuid(), "xlsx", default);
        Assert.Equal(bytes, result.Content);
        Assert.Equal("Monthly report.xlsx", result.FileName);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", result.ContentType);
    }

    [Fact]
    public async Task Schedule_update_preserves_monitor_version_and_frequency()
    {
        var company = Guid.NewGuid();
        var id = Guid.NewGuid();
        var monitor = new ReportMonitorRule("projected_cash", "SEK", 10000, Guid.NewGuid());
        var transport = new TestTransport((_, _, body) =>
        {
            return Json(new ReportScheduleSummary(id, "Daily cash", ["finance.liquidity_forecast"], new(new Dictionary<string, string>()),
                "Europe/Stockholm", 5, 9, 0, false, [], "current_day", true, 4, null, null, null, monitor, "daily"));
        });
        await new ReportingApiClient(transport).SaveScheduleAsync(company, id,
            new("Daily cash", ["finance.liquidity_forecast"], new(new Dictionary<string, string>()), "Europe/Stockholm",
                BusinessDays: false, PeriodPolicy: "current_day", ExpectedVersion: 3, Monitor: monitor, Frequency: "daily"), default);
        var observed = System.Text.Json.JsonSerializer.Deserialize<ReportScheduleRequest>(transport.RequestBody!, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.Equal(HttpMethod.Put, transport.Method);
        Assert.Equal(3, observed!.ExpectedVersion);
        Assert.Equal(monitor, observed.Monitor);
        Assert.Equal("daily", observed.Frequency);
    }

    [Fact]
    public void Result_renders_coverage_amounts_and_only_safe_source_links()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var result = new ReportResult("finance.cash_flow", "Cash flow", new(2026, 11, 12), "Posted journals", "v1",
            new(new Dictionary<string, string>()),
            [new("cash", "Cash movements", [new("amount", "Amount", "money")],
                [new("opening", new Dictionary<string, ReportCell> { ["amount"] = new(Number: 123.45m, Currency: "SEK") })])],
            [new("partial", "Some accounts require mapping.")], [new("blocked", "Complete the mapping before export.")],
            [new("journal", "1", "Open journal", "/finance/accounting/journals?companyId=123"), new("unsafe", "2", "Unsafe source", "javascript:alert(1)")]);
        var cut = context.RenderComponent<ReportResultView>(parameters => parameters.Add(x => x.Result, result));
        Assert.Contains("123", cut.Find(".report-number").TextContent);
        Assert.Contains("SEK", cut.Find(".report-number").TextContent);
        Assert.Contains("Complete the mapping", cut.Find("[role=alert]").TextContent);
        Assert.Contains("Some accounts", cut.Find("[role=status]").TextContent);
        Assert.Single(cut.FindAll("a"));
        Assert.StartsWith("/finance/accounting/journals", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public void Pack_displays_each_child_scope_and_calculation_basis()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var first = new ReportResult("finance.profit_loss", "Profit and loss", DateTime.UtcNow, "posted_journals", "statement-v2",
            new(new Dictionary<string, string> { ["fiscalPeriodId"] = "september" }), [], [], [], []);
        var second = first with { ReportKey = "finance.liquidity_forecast", Title = "Liquidity forecast", Basis = "cash_observations", CalculationVersion = "cash-v3",
            Parameters = new(new Dictionary<string, string> { ["asOfDate"] = "2026-11-12" }) };
        var pack = first with { ReportKey = "reporting.pack", Title = "Financial pack", NativePayload = System.Text.Json.JsonSerializer.SerializeToElement(new[] { first, second }) };
        var cut = context.RenderComponent<ReportResultView>(parameters => parameters.Add(x => x.Result, pack));
        Assert.Contains("september", cut.Markup);
        Assert.Contains("2026-11-12", cut.Markup);
        Assert.Contains("cash-v3", cut.Markup);
        Assert.Contains("Cash Observations", cut.Markup);
    }

    [Fact]
    public void Dynamic_fields_use_authoritative_options_and_emit_changes()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var values = new Dictionary<string, string>();
        var changes = 0;
        var cut = context.RenderComponent<ReportParameterFields>(parameters => parameters
            .Add(x => x.Definitions, [new("fiscalPeriodId", "Fiscal period", "select", true, Options: [new("period1", "October 2026")])])
            .Add(x => x.Values, values).Add(x => x.OnChanged, () => changes++));
        cut.Find("select").Change("period1");
        Assert.Equal("period1", values["fiscalPeriodId"]);
        Assert.Equal(1, changes);
        cut.SetParametersAndRender(parameters => parameters.Add(x => x.Disabled, true));
        Assert.True(cut.Find("select").HasAttribute("disabled"));
    }

    [Fact]
    public void Swedish_report_preview_localizes_metadata_and_keeps_company_values()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("sv-SE");
            using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
            var result = new ReportResult("finance.trial_balance", "Trial balance", new(2026, 11, 12),
                "posted_journals", "v1", new(new Dictionary<string, string>()),
                [new("accounts", "October close", [new("account", "Account")],
                    [new("1000", new Dictionary<string, ReportCell> { ["account"] = new(Text: "Company account") })])],
                [], [new("trial_balance_difference", "The trial balance does not balance.")], []);

            var preview = context.RenderComponent<ReportResultView>(parameters => parameters.Add(x => x.Result, result));
            Assert.Equal("Saldobalans", preview.Find("h2").TextContent);
            Assert.Contains("Bokförda verifikationer", preview.Find("header").TextContent);
            Assert.Equal("October close", preview.Find("h3").TextContent);
            Assert.Equal("Konto", preview.Find("th").TextContent);
            Assert.Contains("Company account", preview.Find("td").TextContent);
            Assert.Contains("Saldobalansen balanserar inte.", preview.Find("[role=alert]").TextContent);

            var fields = context.RenderComponent<ReportParameterFields>(parameters => parameters.Add(x => x.Definitions,
                [new("fiscalPeriodId", "Fiscal period", "select", true, Options: [new("period1", "October close")])]));
            Assert.Contains("Bokföringsperiod", fields.Find("label").TextContent);
            Assert.Equal("October close", fields.Find("option[value=period1]").TextContent);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static ReportRunDetail Run(Guid company, Guid id) => new(
        new(id, company, "finance.profit_loss", "Profit and loss", "queued", "manual", DateTime.UtcNow, null, null, null, null),
        new(new Dictionary<string, string>()), null, []);
    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    private sealed class TestTransport(Func<Guid, string, HttpContent?, HttpResponseMessage> response) : ICompanyApiTransport
    {
        public Uri? BaseAddress => new("https://example.test/");
        public Guid Company { get; private set; }
        public string? Uri { get; private set; }
        public HttpMethod? Method { get; private set; }
        public string? RequestBody { get; private set; }
        public async Task<HttpResponseMessage> SendAsync(Guid companyId, HttpMethod method, string uri, HttpContent? content, CancellationToken cancellationToken)
        {
            Company = companyId; Uri = uri; Method = method;
            RequestBody = content is null ? null : await content.ReadAsStringAsync(cancellationToken);
            return response(companyId, uri, content);
        }
    }
}
