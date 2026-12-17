using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared.Charts;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

public sealed partial class FinanceReportingAgentReadService(IReportingService reporting)
{
    private const int ReportRowLimit = 200;
    private const int PerRowSourceLimit = 20;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<InternalToolExecutionResponse> ExecuteAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        var generate = request.ToolName == ReportAgentToolIds.Generate;
        var scheduleWrite = ReportAgentToolIds.ScheduleWrites.Contains(request.ToolName);
        var execute = generate || scheduleWrite;
        if (request.ActionKind != (execute ? ToolActionType.Execute : ToolActionType.Read) ||
            request.ActorUserId is not Guid actor || actor == Guid.Empty || request.CompanyId == Guid.Empty)
            return InternalToolExecutionResponse.Failed("rejected", "report_read_actor_required",
                Text("An authorized Finance user is required.", "En behörig ekonomianvändare krävs."));
        if (generate && (request.ApprovedRequestId.GetValueOrDefault() == Guid.Empty || request.ExecutionId == Guid.Empty))
            return InternalToolExecutionResponse.Failed("rejected", "report_generation_approval_required",
                Text("Approve the proposed report before generating a saved run.", "Godkänn den föreslagna rapporten innan en sparad körning skapas."));
        if (scheduleWrite && (request.ApprovedRequestId.GetValueOrDefault() == Guid.Empty || request.ExecutionId == Guid.Empty))
            return InternalToolExecutionResponse.Failed("rejected", "report_schedule_approval_required",
                Text("Approve the proposed schedule change before applying it.", "Godkänn den föreslagna schemaändringen innan den genomförs."));

        try
        {
            var metadata = new Dictionary<string, JsonNode?> { ["contractVersion"] = "reporting-v1" };
            if (request.ToolName == ReportAgentToolIds.ExportRun)
                return await ExportRunAsync(request, actor, metadata, ct);
            if (scheduleWrite || request.ToolName is ReportAgentToolIds.ListSchedules or ReportAgentToolIds.ReadSchedule)
                return await HandleScheduleAsync(request, actor, metadata, ct);

            object result;
            if (request.ToolName == ReportAgentToolIds.Catalog)
                result = await reporting.GetCatalogAsync(request.CompanyId, actor, "finance", ct);
            else if (request.ToolName == ReportAgentToolIds.ListRuns)
            {
                var skip = ReadInteger(request, "skip", 0, 0, 10000);
                var take = ReadInteger(request, "take", 20, 1, 50);
                var runs = await reporting.GetHistoryAsync(request.CompanyId, actor, "finance", skip, take, ct);
                result = new { Runs = runs.Select(run => new { Run = run, Url = RunUrl(run) }).ToArray(), Skip = skip, Take = take };
            }
            else if (generate)
            {
                var run = await reporting.GenerateAsync(request.CompanyId, actor, new(
                    FinanceReportKey(request), ReadParameters(request), $"finance-agent-report:{request.ExecutionId:N}"), ct);
                SetRunMetadata(metadata, run.Summary);
                result = new { Run = run.Summary, run.Parameters, Url = RunUrl(run.Summary) };
            }
            else if (request.ToolName == ReportAgentToolIds.ReadRunLine)
            {
                var run = await GetFinanceRunAsync(request, actor, ct);
                SetRunMetadata(metadata, run.Summary);
                result = FinanceReportRunLineEvidence.Read(run, RequiredText(request, "sectionKey"), RequiredText(request, "rowKey"),
                    ReadInteger(request, "sourceOffset", 0, 0, 25000), PerRowSourceLimit);
            }
            else
            {
                ReportResult? report;
                if (request.ToolName == ReportAgentToolIds.ReadRun)
                {
                    var run = await GetFinanceRunAsync(request, actor, ct);
                    report = run.Result;
                    SetRunMetadata(metadata, run.Summary);
                    if (report is null)
                        return Output(new { Run = run.Summary, run.Parameters, Url = RunUrl(run.Summary) }, metadata, generate: false);
                }
                else if (request.ToolName == ReportAgentToolIds.Preview)
                {
                    report = await reporting.PreviewAsync(request.CompanyId, actor, FinanceReportKey(request), ReadParameters(request), ct);
                    metadata["freshness"] = "preview";
                }
                else throw new ReportingException("report_tool_unknown",
                    Text("Choose a registered Finance reporting tool.", "Välj ett registrerat verktyg för ekonomirapportering."));

                result = BoundResult(report, metadata);
            }
            return Output(result, metadata, generate);
        }
        catch (ReportingException ex)
        {
            return InternalToolExecutionResponse.Failed("rejected", ex.Code, ReportError(ex));
        }
        catch (UnauthorizedAccessException)
        {
            return InternalToolExecutionResponse.Failed("forbidden", "report_access_denied",
                Text("Your current access does not permit this report.", "Din nuvarande behörighet ger inte tillgång till rapporten."));
        }
        catch (KeyNotFoundException)
        {
            return request.ToolName is ReportAgentToolIds.ReadSchedule or ReportAgentToolIds.UpdateSchedule or
                ReportAgentToolIds.PauseSchedule or ReportAgentToolIds.ResumeSchedule
                ? InternalToolExecutionResponse.Failed("not_found", "report_schedule_not_found",
                    Text("The schedule is unavailable in this company.", "Schemat är inte tillgängligt för det här företaget."))
                : InternalToolExecutionResponse.Failed("not_found", "report_not_found",
                    Text("The report is unavailable in this company.", "Rapporten är inte tillgänglig för det här företaget."));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return scheduleWrite
                ? InternalToolExecutionResponse.Failed("rejected", "report_schedule_parameters_invalid",
                    Text("Check the schedule name, selected reports, calendar, report filters and version.",
                        "Kontrollera schemats namn, valda rapporter, kalender, rapportfilter och version."))
                : InternalToolExecutionResponse.Failed("rejected", "report_parameters_invalid",
                Text("Use the parameter names and values from the report catalog.", "Använd parameternamnen och värdena från rapportkatalogen."));
        }
    }

    private async Task<ReportRunDetail> GetFinanceRunAsync(InternalToolExecutionRequest request, Guid actor, CancellationToken ct)
    {
        if (ReadId(request, "runId") is not Guid runId)
            throw new ReportingException("report_run_required",
                Text("Choose a saved report run.", "Välj en sparad rapportkörning."));

        var run = await reporting.GetRunAsync(request.CompanyId, actor, runId, ct);
        if (!FinanceReportRunScope.Contains(request.CompanyId, run))
            throw new ReportingException("finance_report_required",
                Text("Choose a Finance report run from this company.", "Välj en ekonomirapportkörning från det här företaget."));
        return run;
    }

    private static ReportResult BoundResult(ReportResult report, Dictionary<string, JsonNode?> metadata)
    {
        var remaining = ReportRowLimit;
        var sections = new List<ReportSection>();
        foreach (var section in report.Sections)
        {
            var rows = section.Rows.Take(remaining).Select(row => row with { Sources = row.Sources?.Take(PerRowSourceLimit).ToArray() }).ToArray();
            sections.Add(section with { Rows = rows });
            remaining -= rows.Length;
        }

        // Keep complete charts only; partial waterfalls or stacks would change their meaning.
        var retainedCells = sections.SelectMany(section => section.Rows.SelectMany(row => row.Cells.Keys
            .Select(column => (section.Key, row.Key, column)))).ToHashSet();
        var charts = new List<ChartDefinition>();
        var remainingPoints = ReportRowLimit;
        foreach (var chart in report.Charts ?? [])
        {
            var points = chart.Series.SelectMany(series => series.Points).ToArray();
            bool Retained(ChartValueReference? source) => source is null ||
                retainedCells.Contains((source.SectionKey, source.RowKey, source.ColumnKey));
            if (points.Length > remainingPoints || points.Any(point => !Retained(point.ValueSource) || !Retained(point.XSource))) continue;
            charts.Add(chart);
            remainingPoints -= points.Length;
        }
        var allRows = report.Sections.SelectMany(section => section.Rows).ToArray();
        var chartsOmitted = (report.Charts?.Count ?? 0) - charts.Count;
        metadata["totalCharts"] = report.Charts?.Count ?? 0;
        metadata["omittedCharts"] = chartsOmitted;
        metadata["totalRows"] = allRows.Length;
        metadata["sourceCount"] = report.Sources.Count;
        metadata["warningCount"] = report.Warnings.Count;
        metadata["blockerCount"] = report.Blockers.Count;
        metadata["currencies"] = JsonSerializer.SerializeToNode(allRows.SelectMany(row => row.Cells.Values)
            .Select(cell => cell.Currency).Where(currency => !string.IsNullOrWhiteSpace(currency))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(), Json);
        metadata["truncated"] = chartsOmitted > 0 || allRows.Length > ReportRowLimit || report.Sources.Count > ReportRowLimit ||
            allRows.Any(row => row.Sources?.Count > PerRowSourceLimit);
        return report with { Sections = sections, Sources = report.Sources.Take(ReportRowLimit).ToArray(), NativePayload = null, Charts = charts };
    }

    private static string FinanceReportKey(InternalToolExecutionRequest request)
    {
        var key = RequiredText(request, "reportKey");
        return FinanceReportRunScope.IsFinanceReport(key)
            ? key
            : throw new ReportingException("finance_report_required",
                Text("Choose a Finance report from the catalog.", "Välj en ekonomirapport från katalogen."));
    }

    private static ReportParameters ReadParameters(InternalToolExecutionRequest request) =>
        new(request.Payload.GetValueOrDefault("parameters")?.Deserialize<Dictionary<string, string>>(Json)
            ?? throw new ArgumentException("Report parameters are required."));

    private static string RequiredText(InternalToolExecutionRequest request, string key) =>
        request.Payload.GetValueOrDefault(key) is JsonValue value &&
        value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) && text.Length <= 256
            ? text
            : throw new ArgumentException("A short text parameter is required.");

    private static int ReadInteger(InternalToolExecutionRequest request, string key, int fallback, int minimum, int maximum)
    {
        var node = request.Payload.GetValueOrDefault(key);
        if (node is null) return fallback;
        return node is JsonValue value && value.TryGetValue<int>(out var number) && number >= minimum && number <= maximum
            ? number : throw new ArgumentException("A parameter exceeds its permitted bounds.");
    }

    internal static string RunUrl(ReportRunSummary run) => $"/finance/reports?companyId={run.CompanyId:D}&runId={run.Id:D}";

    private static void SetRunMetadata(Dictionary<string, JsonNode?> metadata, ReportRunSummary run)
    {
        metadata["runId"] = JsonValue.Create(run.Id);
        metadata["checksum"] = run.Checksum;
        metadata["status"] = run.Status;
        metadata["freshness"] = "retained_result";
        metadata["url"] = RunUrl(run);
        metadata["failureCode"] = run.FailureCode;
    }

    private static InternalToolExecutionResponse Output(object result, Dictionary<string, JsonNode?> metadata, bool generate) =>
        InternalToolExecutionResponse.Succeeded(
            generate
                ? Text("The saved report request is available in report history.", "Begäran om den sparade rapporten finns i rapporthistoriken.")
                : Text("Finance report evidence retrieved.", "Underlaget för ekonomirapporten har hämtats."),
            new() { ["report"] = JsonSerializer.SerializeToNode(result, Json) }, metadata);

    internal static string Text(string en, string sv) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv" ? sv : en;

    public static JsonObject Schema(string tool) => new()
    {
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["properties"] = tool switch
        {
            ReportAgentToolIds.ReadRun => new JsonObject { ["runId"] = RunIdSchema() },
            ReportAgentToolIds.ListRuns => new JsonObject { ["skip"] = IntegerSchema(0, 10000), ["take"] = IntegerSchema(1, 50) },
            ReportAgentToolIds.ReadRunLine => new JsonObject
            {
                ["runId"] = RunIdSchema(),
                ["sectionKey"] = TextSchema(),
                ["rowKey"] = TextSchema(),
                ["sourceOffset"] = IntegerSchema(0, 25000)
            },
            ReportAgentToolIds.Preview or ReportAgentToolIds.Generate => new JsonObject
            {
                ["reportKey"] = TextSchema(),
                ["parameters"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = new JsonObject { ["type"] = "string" } }
            },
            _ => SupplementalProperties(tool)
        },
        ["required"] = tool switch
        {
            ReportAgentToolIds.ReadRun => new JsonArray("runId"),
            ReportAgentToolIds.ReadRunLine => new JsonArray("runId", "sectionKey", "rowKey"),
            ReportAgentToolIds.Preview or ReportAgentToolIds.Generate => new JsonArray("reportKey", "parameters"),
            _ => SupplementalRequired(tool)
        }
    };

    private static JsonObject RunIdSchema() => new() { ["type"] = "string", ["format"] = "uuid" };
    private static JsonObject IntegerSchema(int minimum, int maximum) =>
        new() { ["type"] = "integer", ["minimum"] = minimum, ["maximum"] = maximum };
    private static JsonObject TextSchema() => new() { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 256 };
}
