using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Finance;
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
    public async Task Saved_run_history_is_company_scoped_bounded_and_links_to_report_status()
    {
        var run = ReportRendererTests.Run();
        var reporting = new ReportingStub(run);
        var service = new FinanceReportingAgentReadService(reporting);
        var request = Request(run) with
        {
            ToolName = ReportAgentToolIds.ListRuns,
            Payload = new Dictionary<string, JsonNode?> { ["skip"] = 20, ["take"] = 10 }
        };
        var response = await service.ExecuteAsync(request, default);
        Assert.True(response.Success);
        Assert.Equal(("finance", 20, 10), reporting.LastHistory);
        Assert.Contains(run.Summary.Id.ToString("D"), response.Data["report"]!["runs"]![0]!["url"]!.GetValue<string>());
        Assert.Equal(run.Summary.Status, response.Data["report"]!["runs"]![0]!["run"]!["status"]!.GetValue<string>());

        var tooLarge = await service.ExecuteAsync(request with
        {
            Payload = new Dictionary<string, JsonNode?> { ["take"] = 51 }
        }, default);
        Assert.Equal("report_parameters_invalid", tooLarge.ErrorCode);
    }

    [Fact]
    public async Task Retained_cash_flow_line_returns_only_its_original_vouchers_and_documents()
    {
        var run = ReportRendererTests.Run();
        var company = run.Summary.CompanyId;
        var matchingJournal = Guid.NewGuid();
        var unrelatedJournal = Guid.NewGuid();
        var document = Guid.NewGuid();
        var reportKey = "finance.cash_flow";
        var sourcePayload = new CompleteFinancialReportDto
        {
            CompanyId = company,
            Lines =
            [
                new FinancialReportLineDto { LineKey = "operating", Provenance = new([matchingJournal], [], [], [document], [], [], []) },
                new FinancialReportLineDto { LineKey = "investment", Provenance = new([unrelatedJournal], [], [], [], [], [], []) }
            ]
        };
        var originalRow = run.Result!.Sections[0].Rows[0];
        run = run with
        {
            Summary = run.Summary with { ReportKey = reportKey },
            Result = run.Result with
            {
                ReportKey = reportKey,
                NativePayload = JsonSerializer.SerializeToElement(sourcePayload),
                Sections = [run.Result.Sections[0] with { Key = "lines", Rows = [originalRow with { Key = "operating", Sources = null }] }]
            }
        };
        var request = Request(run) with
        {
            ToolName = ReportAgentToolIds.ReadRunLine,
            Payload = new Dictionary<string, JsonNode?>
            {
                ["runId"] = JsonValue.Create(run.Summary.Id),
                ["sectionKey"] = "lines",
                ["rowKey"] = "operating"
            }
        };
        var response = await new FinanceReportingAgentReadService(new ReportingStub(run)).ExecuteAsync(request, default);
        Assert.True(response.Success, response.UserSafeSummary);
        var evidence = response.Data["report"]!;
        Assert.Equal(2, evidence["sourceCount"]!.GetValue<int>());
        Assert.Equal($"/finance/accounting/journals?companyId={company:D}&journalId={matchingJournal:D}",
            evidence["sources"]![0]!["url"]!.GetValue<string>());
        Assert.Contains(document.ToString("D"), evidence.ToJsonString());
        Assert.DoesNotContain(unrelatedJournal.ToString("D"), evidence.ToJsonString());
        Assert.Equal(run.Result.Basis, evidence["basis"]!.GetValue<string>());
        Assert.Equal(run.Result.CalculationVersion, evidence["calculationVersion"]!.GetValue<string>());
    }

    [Fact]
    public async Task Generate_requires_approval_and_reuses_the_stable_execution_identity()
    {
        var run = ReportRendererTests.Run();
        run = run with { Summary = run.Summary with { Status = "queued", ReportKey = "finance.profit_loss" }, Result = null };
        var reporting = new ReportingStub(run);
        var service = new FinanceReportingAgentReadService(reporting);
        var read = Request(run);
        var period = Guid.NewGuid();
        var execute = read with
        {
            ToolName = ReportAgentToolIds.Generate,
            Context = read.Context with { ActionType = ToolActionType.Execute },
            Payload = new Dictionary<string, JsonNode?>
            {
                ["reportKey"] = "finance.profit_loss",
                ["parameters"] = new JsonObject { ["fiscalPeriodId"] = period.ToString("D") }
            }
        };
        Assert.Equal("report_generation_approval_required", (await service.ExecuteAsync(execute, default)).ErrorCode);
        Assert.Empty(reporting.GenerateRequests);

        execute = execute with { Context = execute.Context with { ApprovedRequestId = Guid.NewGuid() } };
        var first = await service.ExecuteAsync(execute, default);
        var replay = await service.ExecuteAsync(execute, default);
        Assert.True(first.Success, first.UserSafeSummary);
        Assert.True(replay.Success, replay.UserSafeSummary);
        Assert.All(reporting.GenerateRequests, captured =>
        {
            Assert.Equal($"finance-agent-report:{execute.ExecutionId:N}", captured.IdempotencyKey);
            Assert.Equal("finance.profit_loss", captured.ReportKey);
            Assert.Equal(period.ToString("D"), captured.Parameters.Values["fiscalPeriodId"]);
        });
        Assert.Equal("queued", first.Data["report"]!["run"]!["status"]!.GetValue<string>());
        Assert.Equal(first.Metadata["runId"]!.GetValue<Guid>(), replay.Metadata["runId"]!.GetValue<Guid>());
        Assert.DoesNotContain("completed", first.UserSafeSummary, StringComparison.OrdinalIgnoreCase);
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
        public (string? Module, int Skip, int Take)? LastHistory { get; private set; }
        public List<GenerateReportRequest> GenerateRequests { get; } = [];
        public Task<ReportRunDetail> GetRunAsync(Guid companyId, Guid actorUserId, Guid runId, CancellationToken cancellationToken)
        {
            LastCompany = companyId;
            Assert.Equal(run.Summary.CompanyId, companyId);
            Assert.Equal(run.Summary.Id, runId);
            return Task.FromResult(run);
        }
        public Task<IReadOnlyList<ReportCatalogEntry>> GetCatalogAsync(Guid c, Guid a, string? m, CancellationToken ct) => throw new NotSupportedException();
        public Task<ReportResult> PreviewAsync(Guid c, Guid a, string k, ReportParameters p, CancellationToken ct) => throw new NotSupportedException();
        public Task<ReportRunDetail> GenerateAsync(Guid companyId, Guid actorUserId, GenerateReportRequest request, CancellationToken ct)
        {
            Assert.Equal(run.Summary.CompanyId, companyId);
            Assert.NotEqual(Guid.Empty, actorUserId);
            GenerateRequests.Add(request);
            return Task.FromResult(run with { Parameters = request.Parameters });
        }

        public Task<IReadOnlyList<ReportRunSummary>> GetHistoryAsync(Guid companyId, Guid actorUserId, string? module, int skip, int take,
            CancellationToken ct)
        {
            Assert.Equal(run.Summary.CompanyId, companyId);
            Assert.NotEqual(Guid.Empty, actorUserId);
            LastHistory = (module, skip, take);
            return Task.FromResult<IReadOnlyList<ReportRunSummary>>([run.Summary]);
        }
        public Task<ReportDownload> ExportAsync(Guid c, Guid a, Guid r, string f, CancellationToken ct) => throw new NotSupportedException();
        public Task<ReportArtifactSummary> PrepareExportAsync(Guid c, Guid a, Guid r, string f, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<ReportScheduleSummary>> GetSchedulesAsync(Guid c, Guid a, CancellationToken ct) => throw new NotSupportedException();
        public Task<ReportScheduleSummary> SaveScheduleAsync(Guid c, Guid a, Guid? s, ReportScheduleRequest r, CancellationToken ct) => throw new NotSupportedException();
        public Task<FinanceReportScheduleChangeResult> ApplyFinanceScheduleChangeAsync(Guid c, Guid a, FinanceReportScheduleChange r, CancellationToken ct) => throw new NotSupportedException();
    }
}
