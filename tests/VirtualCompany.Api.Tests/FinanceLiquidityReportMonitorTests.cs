using System.Text.Json;
using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Operations.Reporting;
using VirtualCompany.Shared.Reporting;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed class FinanceLiquidityReportMonitorTests
{
    private static readonly DateTime Now = new(2026, 11, 12, 9, 0, 0, DateTimeKind.Utc);
    private static readonly ReportMonitorRule Rule = new("projected_cash", "SEK", 500m, Guid.NewGuid());

    [Fact]
    public void Fresh_complete_evidence_returns_horizon_cash_in_the_selected_currency()
    {
        var result = FinanceLiquidityReportMonitor.Evaluate(Forecast(Now.AddMinutes(-10)), Rule, Now, 60);
        Assert.Null(result.Reason);
        Assert.Equal(400m, result.ProjectedCash);
    }

    [Fact]
    public void Fresh_report_does_not_make_stale_cash_evidence_current()
    {
        var result = FinanceLiquidityReportMonitor.Evaluate(Forecast(Now.AddDays(-2)), Rule, Now, 60);
        Assert.NotNull(result.Reason);
        Assert.Null(result.ProjectedCash);
    }

    [Fact]
    public void Partial_coverage_and_missing_currency_suppress_threshold_evaluation()
    {
        Assert.NotNull(FinanceLiquidityReportMonitor.Evaluate(Forecast(Now, ["Opening balance only"]), Rule, Now, 60).Reason);
        Assert.NotNull(FinanceLiquidityReportMonitor.Evaluate(Forecast(Now), Rule with { Currency = "EUR" }, Now, 60).Reason);
    }

    [Fact]
    public void Native_evidence_must_belong_to_the_retained_run_company()
    {
        var run = Forecast(Now);
        run = run with { Summary = run.Summary with { CompanyId = Guid.NewGuid() } };
        Assert.NotNull(FinanceLiquidityReportMonitor.Evaluate(run, Rule, Now, 60).Reason);
    }

    private static ReportRunDetail Forecast(DateTime observed, IReadOnlyList<string>? gaps = null)
    {
        var run = ReportRendererTests.Run();
        var native = new FinanceOperationalReportDto(run.Summary.CompanyId, DateOnly.FromDateTime(Now), Now,
            DateOnly.FromDateTime(Now.AddDays(14)), "Europe/Stockholm", "forecast-v1", "Horizon cash", "Full payment of recorded obligations",
            "SEK", null, [], [], [new("SEK", 100m, 0m, 700m, 0m, 1000m, 100m, 700m, 400m)],
            [new(Guid.NewGuid(), "Bank", 1000m, "SEK", observed, "Recorded balance")], gaps ?? []);
        return run with { Summary = run.Summary with { ReportKey = "finance.liquidity_forecast" },
            Result = run.Result! with { ReportKey = "finance.liquidity_forecast", NativePayload = JsonSerializer.SerializeToElement(native) } };
    }
}
