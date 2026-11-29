using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared.Charts;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

public sealed class FinanceReportingAgentReadService(IReportingService reporting)
{
    public async Task<InternalToolExecutionResponse> ExecuteAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        if (request.ActionKind != ToolActionType.Read || request.ActorUserId is not Guid actor || actor == Guid.Empty)
            return InternalToolExecutionResponse.Failed("rejected", "report_read_actor_required", "An authorized Finance reader is required.");
        try
        {
            var metadata = new Dictionary<string, JsonNode?> { ["contractVersion"] = "reporting-v1" };
            object result;
            if (request.ToolName == ReportAgentToolIds.Catalog)
                result = await reporting.GetCatalogAsync(request.CompanyId, actor, "finance", ct);
            else
            {
                ReportResult? report;
                if (request.ToolName == ReportAgentToolIds.ReadRun)
                {
                    var value = request.Payload.GetValueOrDefault("runId") as JsonValue;
                    var runId = Guid.Empty;
                    if (value is null || !(value.TryGetValue<Guid>(out runId) ||
                        value.TryGetValue<string>(out var text) && Guid.TryParse(text, out runId)) || runId == Guid.Empty)
                        throw new ReportingException("report_run_required", "Choose a retained report run.");
                    var run = await reporting.GetRunAsync(request.CompanyId, actor, runId, ct);
                    var financePack = run.Summary.ReportKey == "reporting.pack" && run.Result?.NativePayload is { } pack &&
                        pack.ValueKind == JsonValueKind.Array &&
                        pack.Deserialize<ReportResult[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web)) is { Length: > 0 } children &&
                        children.All(child => child.ReportKey.StartsWith("finance.", StringComparison.Ordinal));
                    if (!run.Summary.ReportKey.StartsWith("finance.", StringComparison.Ordinal) && !financePack)
                        throw new ReportingException("finance_report_required", "Choose a Finance report run.");
                    report = run.Result;
                    metadata["runId"] = JsonValue.Create(runId);
                    metadata["checksum"] = run.Summary.Checksum;
                    metadata["status"] = run.Summary.Status;
                    metadata["freshness"] = "retained_result";
                }
                else if (request.ToolName == ReportAgentToolIds.Preview)
                {
                    var key = request.Payload.GetValueOrDefault("reportKey")?.ToString() ?? "";
                    if (!key.StartsWith("finance.", StringComparison.Ordinal))
                        throw new ReportingException("finance_report_required", "Choose a Finance report from the catalog.");
                    var values = request.Payload.GetValueOrDefault("parameters")?.Deserialize<Dictionary<string, string>>() ?? [];
                    report = await reporting.PreviewAsync(request.CompanyId, actor, key, new(values), ct);
                    metadata["freshness"] = "preview";
                }
                else throw new ReportingException("report_tool_unknown", "Choose a registered report read tool.");

                var totalRows = report?.Sections.Sum(section => section.Rows.Count) ?? 0;
                var remaining = 200;
                var sections = new List<ReportSection>();
                foreach (var section in report?.Sections ?? [])
                {
                    var rows = section.Rows.Take(remaining).Select(row => row with { Sources = row.Sources?.Take(20).ToArray() }).ToArray();
                    sections.Add(section with { Rows = rows });
                    remaining -= rows.Length;
                }
                // Keep complete charts only; partial waterfalls or stacks would change their meaning.
                var retainedCells = sections.SelectMany(section => section.Rows.SelectMany(row => row.Cells.Keys
                    .Select(column => (section.Key, row.Key, column)))).ToHashSet();
                var charts = new List<ChartDefinition>();
                var remainingPoints = 200;
                foreach (var chart in report?.Charts ?? [])
                {
                    var points = chart.Series.SelectMany(series => series.Points).ToArray();
                    bool Retained(ChartValueReference? source) => source is null ||
                        retainedCells.Contains((source.SectionKey, source.RowKey, source.ColumnKey));
                    if (points.Length > remainingPoints || points.Any(point => !Retained(point.ValueSource) || !Retained(point.XSource))) continue;
                    charts.Add(chart);
                    remainingPoints -= points.Length;
                }
                var chartsOmitted = (report?.Charts?.Count ?? 0) - charts.Count;
                metadata["totalCharts"] = report?.Charts?.Count ?? 0;
                metadata["omittedCharts"] = chartsOmitted;
                metadata["totalRows"] = totalRows;
                metadata["truncated"] = chartsOmitted > 0 || totalRows > 200 || report?.Sources.Count > 200 ||
                    report?.Sections.Any(section => section.Rows.Any(row => row.Sources?.Count > 20)) == true;
                result = report is null ? new { State = "Report result pending" } : (object)(report with
                {
                    Sections = sections, Sources = report.Sources.Take(200).ToArray(), NativePayload = null, Charts = charts
                });
            }
            return InternalToolExecutionResponse.Succeeded("Finance report evidence retrieved.",
                new() { ["report"] = JsonSerializer.SerializeToNode(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)) }, metadata);
        }
        catch (ReportingException ex)
        {
            return InternalToolExecutionResponse.Failed("rejected", ex.Code, ex.Message);
        }
        catch (UnauthorizedAccessException)
        {
            return InternalToolExecutionResponse.Failed("forbidden", "report_access_denied", "Your current access does not permit this report.");
        }
        catch (KeyNotFoundException)
        {
            return InternalToolExecutionResponse.Failed("not_found", "report_not_found", "The report is unavailable in this company.");
        }
        catch (JsonException)
        {
            return InternalToolExecutionResponse.Failed("rejected", "report_parameters_invalid", "Use the parameter names and values from the report catalog.");
        }
    }

    public static JsonObject Schema(string tool) => new()
    {
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["properties"] = tool switch
        {
            ReportAgentToolIds.ReadRun => new JsonObject { ["runId"] = new JsonObject { ["type"] = "string", ["format"] = "uuid" } },
            ReportAgentToolIds.Preview => new JsonObject
            {
                ["reportKey"] = new JsonObject { ["type"] = "string" },
                ["parameters"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = new JsonObject { ["type"] = "string" } }
            },
            _ => new JsonObject()
        },
        ["required"] = tool switch
        {
            ReportAgentToolIds.ReadRun => new JsonArray("runId"),
            ReportAgentToolIds.Preview => new JsonArray("reportKey", "parameters"),
            _ => new JsonArray()
        }
    };
}
