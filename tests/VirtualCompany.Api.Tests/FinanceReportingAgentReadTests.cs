using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Infrastructure.Operations.Reporting;
using VirtualCompany.Shared.Reporting;
using VirtualCompany.Shared.Charts;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed class FinanceReportingAgentReadTests
{
    [Fact]
    public async Task Agent_omits_complete_charts_whose_source_rows_are_outside_evidence_limit()
    {
        var run = ReportRendererTests.Run();
        var section = run.Result!.Sections[0];
        ChartDefinition Chart(string key, string row) => new(key, key, ChartKinds.Bar,
            [new("amount", "Amount", [new(row, row, 1234.56m, ValueSource: new(section.Key, row, "amount"))])]);
        run = run with { Result = run.Result with
        {
            Sections = [section with { Rows = Enumerable.Range(0, 201).Select(i => section.Rows[0] with { Key = i.ToString() }).ToArray() }],
            Charts = [Chart("visible", "0"), Chart("omitted", "200")]
        } };
        var response = await new FinanceReportingAgentReadService(new ReportingStub(run)).ExecuteAsync(Request(run), default);
        Assert.True(response.Success);
        Assert.Equal(2, response.Metadata["totalCharts"]!.GetValue<int>());
        Assert.Equal(1, response.Metadata["omittedCharts"]!.GetValue<int>());
        Assert.Single(response.Data["report"]!["charts"]!.AsArray());
        Assert.Equal("visible", response.Data["report"]!["charts"]![0]!["key"]!.GetValue<string>());
    }

    [Fact]
    public async Task Retained_read_keeps_run_checksum_and_bounds_rows_with_explicit_truncation()
    {
        var run = ReportRendererTests.Run();
        var section = run.Result!.Sections[0];
        run = run with { Result = run.Result with { Sections = [section with
            { Rows = Enumerable.Range(0, 201).Select(i => section.Rows[0] with { Key = i.ToString() }).ToArray() }] } };
        var fake = new ReportingStub(run);
        var response = await new FinanceReportingAgentReadService(fake).ExecuteAsync(Request(run), default);
        Assert.True(response.Success, response.ErrorCode + ": " + response.UserSafeSummary);
        Assert.Equal(run.Summary.Id, response.Metadata["runId"]!.GetValue<Guid>());
        Assert.Equal(run.Summary.Checksum, response.Metadata["checksum"]!.GetValue<string>());
        Assert.True(response.Metadata["truncated"]!.GetValue<bool>());
        Assert.Equal(201, response.Metadata["totalRows"]!.GetValue<int>());
        Assert.Equal(200, response.Data["report"]!["sections"]![0]!["rows"]!.AsArray().Count);
        Assert.Equal(run.Summary.CompanyId, fake.LastCompany);
    }

    [Fact]
    public async Task Read_tools_require_an_actor_and_read_action()
    {
        var run = ReportRendererTests.Run();
        var fake = new ReportingStub(run);
        var request = Request(run);
        var service = new FinanceReportingAgentReadService(fake);
        Assert.False((await service.ExecuteAsync(request with { Context = request.Context with { ActorUserId = null } }, default)).Success);
        Assert.False((await service.ExecuteAsync(request with { Context = request.Context with { ActionType = ToolActionType.Execute } }, default)).Success);
        Assert.Null(fake.LastCompany);
    }

    [Fact]
    public async Task Retained_finance_pack_can_be_read_through_the_same_authorized_service()
    {
        var run = ReportRendererTests.Run();
        run = run with { Summary = run.Summary with { ReportKey = "reporting.pack" },
            Result = run.Result! with { ReportKey = "reporting.pack", NativePayload = JsonSerializer.SerializeToElement(new[] { run.Result }) } };
        var request = Request(run);
        request = request with { Payload = new Dictionary<string, JsonNode?> { ["runId"] = JsonValue.Create(run.Summary.Id.ToString()) } };
        var response = await new FinanceReportingAgentReadService(new ReportingStub(run)).ExecuteAsync(request, default);
        Assert.True(response.Success, response.ErrorCode + ": " + response.UserSafeSummary);
    }

    [Fact]
    public void Registry_and_coverage_own_every_new_tool_as_read_only()
    {
        var registry = new StaticCompanyToolRegistry();
        EffectiveFinanceAgentCoverageCatalogue.Validate(registry, FinanceAgentCoverageCatalogue.Manifests);
        foreach (var key in ReportAgentToolIds.All)
        {
            Assert.True(registry.TryGetTool(key, out var tool));
            Assert.Equal(ToolActionType.Read, Assert.Single(tool.SupportedActions));
            Assert.Contains("finance", tool.Scopes);
        }
    }

    private static InternalToolExecutionRequest Request(ReportRunDetail run) => new(ReportAgentToolIds.ReadRun,
        new(run.Summary.CompanyId, Guid.NewGuid(), Guid.NewGuid(), ToolActionType.Read, "finance", ActorUserId: Guid.NewGuid()),
        new Dictionary<string, JsonNode?> { ["runId"] = JsonValue.Create(run.Summary.Id) });

    private sealed class ReportingStub(ReportRunDetail run) : IReportingService
    {
        public Guid? LastCompany { get; private set; }
        public Task<ReportRunDetail> GetRunAsync(Guid companyId, Guid actorUserId, Guid runId, CancellationToken cancellationToken)
        {
            LastCompany = companyId;
            Assert.Equal(run.Summary.CompanyId, companyId);
            Assert.Equal(run.Summary.Id, runId);
            return Task.FromResult(run);
        }
        public Task<IReadOnlyList<ReportCatalogEntry>> GetCatalogAsync(Guid c, Guid a, string? m, CancellationToken ct) => throw new NotSupportedException();
        public Task<ReportResult> PreviewAsync(Guid c, Guid a, string k, ReportParameters p, CancellationToken ct) => throw new NotSupportedException();
        public Task<ReportRunDetail> GenerateAsync(Guid c, Guid a, GenerateReportRequest r, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<ReportRunSummary>> GetHistoryAsync(Guid c, Guid a, string? m, int s, int t, CancellationToken ct) => throw new NotSupportedException();
        public Task<ReportDownload> ExportAsync(Guid c, Guid a, Guid r, string f, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<ReportScheduleSummary>> GetSchedulesAsync(Guid c, Guid a, CancellationToken ct) => throw new NotSupportedException();
        public Task<ReportScheduleSummary> SaveScheduleAsync(Guid c, Guid a, Guid? s, ReportScheduleRequest r, CancellationToken ct) => throw new NotSupportedException();
    }
}
