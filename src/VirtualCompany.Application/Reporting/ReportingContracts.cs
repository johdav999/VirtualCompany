using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Application.Reporting;

public interface IReportProvider
{
    string Module { get; }
    IReadOnlyCollection<string> ReportKeys { get; }
    Task AuthorizeAsync(Guid companyId, Guid actorUserId, string reportKey, CancellationToken cancellationToken);
    Task<IReadOnlyList<ReportCatalogEntry>> GetCatalogAsync(Guid companyId, Guid actorUserId, CancellationToken cancellationToken);
    ReportResult LocalizeForExport(ReportResult retained) => retained;
    Task<ReportResult> GenerateAsync(Guid companyId, Guid actorUserId, string reportKey,
        ReportParameters parameters, CancellationToken cancellationToken);
    Task<ReportParameters> ResolveScheduledParametersAsync(Guid companyId, Guid actorUserId,
        string reportKey, ReportParameters parameters, string periodPolicy, DateOnly localOccurrence,
        CancellationToken cancellationToken);
}

public interface IReportingService
{
    Task<IReadOnlyList<ReportCatalogEntry>> GetCatalogAsync(Guid companyId, Guid actorUserId, string? module, CancellationToken cancellationToken);
    Task<ReportResult> PreviewAsync(Guid companyId, Guid actorUserId, string reportKey, ReportParameters parameters, CancellationToken cancellationToken);
    Task<ReportRunDetail> GenerateAsync(Guid companyId, Guid actorUserId, GenerateReportRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<ReportRunSummary>> GetHistoryAsync(Guid companyId, Guid actorUserId, string? module, int skip, int take, CancellationToken cancellationToken);
    Task<ReportRunDetail> GetRunAsync(Guid companyId, Guid actorUserId, Guid runId, CancellationToken cancellationToken);
    Task<ReportDownload> ExportAsync(Guid companyId, Guid actorUserId, Guid runId, string format, CancellationToken cancellationToken);
    Task<ReportArtifactSummary> PrepareExportAsync(Guid companyId, Guid actorUserId, Guid runId, string format, CancellationToken cancellationToken);
    Task<IReadOnlyList<ReportScheduleSummary>> GetSchedulesAsync(Guid companyId, Guid actorUserId, CancellationToken cancellationToken);
    Task<ReportScheduleSummary> SaveScheduleAsync(Guid companyId, Guid actorUserId, Guid? scheduleId, ReportScheduleRequest request, CancellationToken cancellationToken);
    Task<FinanceReportScheduleChangeResult> ApplyFinanceScheduleChangeAsync(Guid companyId, Guid actorUserId,
        FinanceReportScheduleChange change, CancellationToken cancellationToken);
}

public sealed record ReportDownload(string FileName, string ContentType, byte[] Content, string Checksum);

public sealed record FinanceReportScheduleSettings(
    string? Name, IReadOnlyList<string>? ReportKeys, ReportParameters? Parameters, string? TimeZoneId,
    int? DayOfMonth, int? Hour, int? Minute, bool? BusinessDays, IReadOnlyList<DateOnly>? Holidays,
    string? PeriodPolicy, string? Frequency);

public sealed record FinanceReportScheduleChange(string Tool, Guid ExecutionId, Guid ApprovalId, Guid? ScheduleId,
    int? ExpectedVersion, FinanceReportScheduleSettings? Settings);

public sealed record FinanceReportScheduleChangeResult(Guid ScheduleId, int Version, bool Enabled, DateTime? NextRunUtc,
    DateTime RecordedUtc, bool Replayed);

public interface IReportRenderer
{
    string Format { get; }
    ReportDownload Render(ReportRunDetail run);
    Task<ReportDownload> RenderAsync(ReportRunDetail run, CancellationToken cancellationToken)
        => Task.FromResult(Render(run));
}

public interface IReportCompletionHandler
{
    Task ValidateScheduleAsync(Guid companyId, Guid actorUserId, ReportScheduleRequest schedule, CancellationToken cancellationToken);
    Task HandleAsync(Guid companyId, Guid actorUserId, ReportRunDetail run, CancellationToken cancellationToken);
}

public sealed class ReportingException(string code, string message, bool conflict = false) : Exception(message)
{
    public string Code { get; } = code;
    public bool Conflict { get; } = conflict;
}
