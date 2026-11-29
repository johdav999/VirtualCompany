using System.Text.Json;
using VirtualCompany.Shared.Charts;

namespace VirtualCompany.Shared.Reporting;

public sealed record ReportParameterOption(string Value, string Label);
public sealed record ReportParameterDefinition(string Key, string Label, string Type, bool Required = false,
    string? DefaultValue = null, IReadOnlyList<ReportParameterOption>? Options = null);
public sealed record ReportCatalogEntry(string Key, string Module, string Title, string Description,
    IReadOnlyList<ReportParameterDefinition> Parameters, IReadOnlyList<string> Formats,
    bool CanSchedule, bool CanMonitor, bool Available = true, string? UnavailableReason = null);
public sealed record ReportParameters(IReadOnlyDictionary<string, string> Values);
public sealed record ReportSource(string Kind, string Reference, string Label, string? Url = null);
public sealed record ReportIssue(string Code, string Message);
public sealed record ReportColumn(string Key, string Label, string Type = "text");
public sealed record ReportCell(string? Text = null, decimal? Number = null, string? Currency = null);
public sealed record ReportRow(string Key, IReadOnlyDictionary<string, ReportCell> Cells,
    IReadOnlyList<ReportSource>? Sources = null);
public sealed record ReportSection(string Key, string Title, IReadOnlyList<ReportColumn> Columns,
    IReadOnlyList<ReportRow> Rows);
public sealed record ReportResult(string ReportKey, string Title, DateTime GeneratedUtc,
    string Basis, string CalculationVersion, ReportParameters Parameters,
    IReadOnlyList<ReportSection> Sections, IReadOnlyList<ReportIssue> Warnings,
    IReadOnlyList<ReportIssue> Blockers, IReadOnlyList<ReportSource> Sources,
    JsonElement? NativePayload = null, IReadOnlyList<ChartDefinition>? Charts = null);
public sealed record GenerateReportRequest(string ReportKey, ReportParameters Parameters, string IdempotencyKey);
public sealed record ReportRunSummary(Guid Id, Guid CompanyId, string ReportKey, string Title,
    string Status, string Trigger, DateTime CreatedUtc, DateTime? CompletedUtc,
    string? FailureCode, string? FailureMessage, string? Checksum, Guid? ScheduleId = null);
public sealed record ReportRunDetail(ReportRunSummary Summary, ReportParameters Parameters,
    ReportResult? Result, IReadOnlyList<ReportArtifactSummary> Artifacts, ReportMonitorRule? Monitor = null);
public sealed record ReportArtifactSummary(Guid Id, string Format, string FileName, string ContentType,
    string Checksum, DateTime CreatedUtc);
public sealed record ReportMonitorRule(string MetricKey, string Currency, decimal Threshold, Guid AutonomyGrantId);
public sealed record ReportScheduleRequest(string Name, IReadOnlyList<string> ReportKeys,
    ReportParameters Parameters, string TimeZoneId, int DayOfMonth = 5, int Hour = 9, int Minute = 0,
    bool BusinessDays = true, IReadOnlyList<DateOnly>? Holidays = null,
    string PeriodPolicy = "previous_month", bool Enabled = true, int? ExpectedVersion = null,
    ReportMonitorRule? Monitor = null, string Frequency = "monthly");
public sealed record ReportScheduleSummary(Guid Id, string Name, IReadOnlyList<string> ReportKeys,
    ReportParameters Parameters, string TimeZoneId, int DayOfMonth, int Hour, int Minute,
    bool BusinessDays, IReadOnlyList<DateOnly> Holidays, string PeriodPolicy, bool Enabled,
    int Version, DateTime? NextRunUtc, DateTime? LastRunUtc, string? LastOutcome, ReportMonitorRule? Monitor = null,
    string Frequency = "monthly");
