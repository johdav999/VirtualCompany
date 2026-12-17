using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

public sealed partial class FinanceReportingAgentReadService
{
    private static readonly string[] ExportFormats = ["csv", "xlsx", "pdf", "json"];
    private static readonly string[] ScheduleSettingKeys =
        ["name", "reportKeys", "parameters", "timeZoneId", "dayOfMonth", "hour", "minute", "businessDays", "holidays", "periodPolicy", "frequency"];

    private async Task<InternalToolExecutionResponse> ExportRunAsync(InternalToolExecutionRequest request, Guid actor,
        Dictionary<string, JsonNode?> metadata, CancellationToken ct)
    {
        var format = RequiredText(request, "format");
        if (!ExportFormats.Contains(format, StringComparer.Ordinal))
            throw new ReportingException("report_export_format_invalid",
                Text("Choose CSV, Excel, PDF, or JSON for the export.", "Välj CSV, Excel, PDF eller JSON för exporten."));
        var run = await GetFinanceRunAsync(request, actor, ct);
        var artifact = await reporting.PrepareExportAsync(request.CompanyId, actor, run.Summary.Id, format, ct);
        SetRunMetadata(metadata, run.Summary);
        var result = new
        {
            RunId = run.Summary.Id,
            RunChecksum = run.Summary.Checksum,
            Format = format,
            ArtifactId = artifact.Id,
            artifact.FileName,
            artifact.ContentType,
            ArtifactChecksum = artifact.Checksum,
            artifact.CreatedUtc,
            Url = RunUrl(run.Summary)
        };
        return ReportOutput(result, metadata,
            Text("The export is ready. Open the saved report to download it.",
                "Exporten är klar. Öppna den sparade rapporten för att ladda ned den."));
    }

    private async Task<InternalToolExecutionResponse> HandleScheduleAsync(InternalToolExecutionRequest request, Guid actor,
        Dictionary<string, JsonNode?> metadata, CancellationToken ct)
    {
        var url = $"/finance/reports?companyId={request.CompanyId:D}";
        metadata["url"] = url;
        if (request.ToolName == ReportAgentToolIds.ListSchedules)
        {
            var schedules = await reporting.GetSchedulesAsync(request.CompanyId, actor, ct);
            var visible = schedules.Where(schedule => FinanceReportRunScope.ContainsReportKeys(schedule.ReportKeys)).Select(schedule => new
            {
                schedule.Id, schedule.Name, schedule.ReportKeys, schedule.Frequency, schedule.Enabled, schedule.Version,
                schedule.TimeZoneId, schedule.NextRunUtc, schedule.LastRunUtc, schedule.LastOutcome
            }).ToArray();
            return ReportOutput(new { Schedules = visible, Url = url }, metadata,
                Text("Your Finance report schedules are available under Reports and Schedules.",
                    "Dina ekonomirapportscheman finns under Rapporter och Scheman."));
        }

        var creates = request.ToolName == ReportAgentToolIds.CreateSchedule;
        Guid? scheduleId = creates ? null : ReadId(request, "scheduleId") ?? throw new KeyNotFoundException();
        if (request.ToolName == ReportAgentToolIds.ReadSchedule)
        {
            var schedules = await reporting.GetSchedulesAsync(request.CompanyId, actor, ct);
            var schedule = schedules.SingleOrDefault(item =>
                item.Id == scheduleId && FinanceReportRunScope.ContainsReportKeys(item.ReportKeys)) ?? throw new KeyNotFoundException();
            return ReportOutput(new { Schedule = schedule, Url = $"{url}&scheduleId={schedule.Id:D}" }, metadata,
                Text("The report schedule and its current status are available.",
                    "Rapportschemat och dess aktuella status har hämtats."));
        }

        var settings = request.ToolName is ReportAgentToolIds.CreateSchedule or ReportAgentToolIds.UpdateSchedule
            ? ReadScheduleSettings(request, creates) : null;
        var version = creates ? (int?)null : ReadInteger(request, "expectedVersion", 0, 1, int.MaxValue);
        var change = await reporting.ApplyFinanceScheduleChangeAsync(request.CompanyId, actor,
            new(request.ToolName, request.ExecutionId, request.ApprovedRequestId!.Value, scheduleId, version, settings), ct);
        metadata["scheduleId"] = JsonValue.Create(change.ScheduleId);
        metadata["scheduleVersion"] = change.Version;
        metadata["status"] = change.Enabled ? "active" : "paused";
        metadata["url"] = $"{url}&scheduleId={change.ScheduleId:D}";
        var summary = change.Replayed
            ? Text("This approved change was already recorded. Read the schedule for its current status.",
                "Den godkända ändringen har redan registrerats. Läs schemat för att se aktuell status.")
            : change.Enabled
                ? Text("The report schedule is active. The next run is shown in Reports.",
                    "Rapportschemat är aktivt. Nästa körning visas i Rapporter.")
                : Text("The report schedule is paused.", "Rapportschemat är pausat.");
        return ReportOutput(new { Change = change, Url = metadata["url"] }, metadata, summary);
    }

    private static FinanceReportScheduleSettings ReadScheduleSettings(InternalToolExecutionRequest request, bool creates)
    {
        if (!ScheduleSettingKeys.Any(request.Payload.ContainsKey))
            throw new ArgumentException("At least one schedule setting is required.");
        if (creates && (CreateScheduleRequired.Any(key => request.Payload.GetValueOrDefault(key) is null) ||
            RequiredText(request, "frequency") == "monthly" && request.Payload.GetValueOrDefault("dayOfMonth") is null))
            throw new ArgumentException("The schedule calendar, name and selected reports are required.");

        string? ReadText(string key) => request.Payload.ContainsKey(key) ? RequiredText(request, key) : null;
        int? ReadNumber(string key, int minimum, int maximum) => request.Payload.ContainsKey(key)
            ? ReadInteger(request, key, -1, minimum, maximum)
            : null;
        return new FinanceReportScheduleSettings(
            ReadText("name"), request.Payload.GetValueOrDefault("reportKeys")?.Deserialize<string[]>(Json),
            request.Payload.ContainsKey("parameters") ? ReadParameters(request) : null,
            ReadText("timeZoneId"), ReadNumber("dayOfMonth", 1, 28), ReadNumber("hour", 0, 23), ReadNumber("minute", 0, 59),
            request.Payload.ContainsKey("businessDays")
                ? request.Payload.GetValueOrDefault("businessDays")?.Deserialize<bool>(Json) ?? throw new ArgumentException("Business days must be true or false.")
                : null,
            request.Payload.GetValueOrDefault("holidays")?.Deserialize<DateOnly[]>(Json), ReadText("periodPolicy"), ReadText("frequency"));
    }

    private static Guid? ReadId(InternalToolExecutionRequest request, string field)
    {
        var value = request.Payload.GetValueOrDefault(field) as JsonValue;
        return value is not null && (value.TryGetValue<Guid>(out var id) ||
            value.TryGetValue<string>(out var idText) && Guid.TryParse(idText, out id)) && id != Guid.Empty ? id : null;
    }

    private static InternalToolExecutionResponse ReportOutput(object result, Dictionary<string, JsonNode?> metadata, string summary) =>
        InternalToolExecutionResponse.Succeeded(summary, new() { ["report"] = JsonSerializer.SerializeToNode(result, Json) }, metadata);

    private static string ReportError(ReportingException ex) => ex.Code switch
    {
        "report_not_complete" => Text("Open a completed report before exporting.", "Öppna en färdig rapport innan du exporterar."),
        "report_export_limit" => Text("The export is too large. Run the report with a smaller scope.",
            "Exporten är för stor. Kör rapporten med ett mindre urval."),
        "report_artifact_integrity" => Text("The saved export could not be verified.", "Den sparade exporten kunde inte verifieras."),
        "report_schedule_conflict" => Text("The schedule changed. Reload it before proposing the update again.",
            "Schemat har ändrats. Läs in det igen innan du föreslår uppdateringen på nytt."),
        _ => ex.Message
    };

    private static JsonObject SupplementalProperties(string tool)
    {
        var fields = new JsonObject();
        if (tool == ReportAgentToolIds.ExportRun)
            return new JsonObject { ["runId"] = RunIdSchema(), ["format"] = Choice(ExportFormats) };
        if (tool is ReportAgentToolIds.ReadSchedule or ReportAgentToolIds.UpdateSchedule or ReportAgentToolIds.PauseSchedule or ReportAgentToolIds.ResumeSchedule)
            fields["scheduleId"] = RunIdSchema();
        if (tool is ReportAgentToolIds.UpdateSchedule or ReportAgentToolIds.PauseSchedule or ReportAgentToolIds.ResumeSchedule)
            fields["expectedVersion"] = IntegerSchema(1, int.MaxValue);
        if (tool is ReportAgentToolIds.CreateSchedule or ReportAgentToolIds.UpdateSchedule)
        {
            fields["name"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 200 };
            fields["reportKeys"] = new JsonObject
            {
                ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 20, ["uniqueItems"] = true, ["items"] = TextSchema()
            };
            fields["parameters"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = new JsonObject { ["type"] = "string" } };
            fields["timeZoneId"] = TextSchema();
            fields["dayOfMonth"] = IntegerSchema(1, 28);
            fields["hour"] = IntegerSchema(0, 23);
            fields["minute"] = IntegerSchema(0, 59);
            fields["businessDays"] = new JsonObject { ["type"] = "boolean" };
            fields["holidays"] = new JsonObject
            {
                ["type"] = "array", ["maxItems"] = 366, ["items"] = new JsonObject { ["type"] = "string", ["format"] = "date" }
            };
            fields["periodPolicy"] = Choice("previous_month", "fixed", "current_day");
            fields["frequency"] = Choice("monthly", "daily");
        }
        return fields;
    }

    private static readonly string[] CreateScheduleRequired =
        ["name", "reportKeys", "timeZoneId", "hour", "minute", "businessDays", "periodPolicy", "frequency"];

    private static JsonArray SupplementalRequired(string tool) => tool switch
    {
        ReportAgentToolIds.ExportRun => new JsonArray("runId", "format"),
        ReportAgentToolIds.ReadSchedule => new JsonArray("scheduleId"),
        ReportAgentToolIds.CreateSchedule => new JsonArray(CreateScheduleRequired.Select(key => (JsonNode?)JsonValue.Create(key)).ToArray()),
        ReportAgentToolIds.UpdateSchedule or ReportAgentToolIds.PauseSchedule or ReportAgentToolIds.ResumeSchedule =>
            new JsonArray("scheduleId", "expectedVersion"),
        _ => new JsonArray()
    };

    private static JsonObject Choice(params string[] values) => new()
    {
        ["type"] = "string",
        ["enum"] = new JsonArray(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray())
    };
}
