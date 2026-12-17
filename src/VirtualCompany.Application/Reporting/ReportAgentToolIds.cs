namespace VirtualCompany.Application.Reporting;

public static class ReportAgentToolIds
{
    public const string Catalog = "finance.reports.catalog";
    public const string Preview = "finance.reports.preview";
    public const string ReadRun = "finance.reports.read_run";
    public const string ListRuns = "finance.reports.list_runs";
    public const string ReadRunLine = "finance.reports.read_run_line";
    public const string Generate = "finance.reports.generate";
    public const string ExportRun = "finance.reports.export_run";
    public const string ListSchedules = "finance.reports.list_schedules";
    public const string ReadSchedule = "finance.reports.read_schedule";
    public const string CreateSchedule = "finance.reports.create_schedule";
    public const string UpdateSchedule = "finance.reports.update_schedule";
    public const string PauseSchedule = "finance.reports.pause_schedule";
    public const string ResumeSchedule = "finance.reports.resume_schedule";

    public static IReadOnlyList<string> All { get; } = [Catalog, Preview, ReadRun, ListRuns, ReadRunLine];
    public static IReadOnlyList<string> SupplementalReads { get; } = [ExportRun, ListSchedules, ReadSchedule];
    public static IReadOnlyList<string> ScheduleWrites { get; } = [CreateSchedule, UpdateSchedule, PauseSchedule, ResumeSchedule];
}
