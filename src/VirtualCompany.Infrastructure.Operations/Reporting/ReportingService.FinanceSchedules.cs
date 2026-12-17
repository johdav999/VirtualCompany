using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Shared.Reporting;
using static VirtualCompany.Infrastructure.Operations.Reporting.FinanceReportingAgentReadService;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

public sealed partial class ReportingService
{
    internal const string FinanceScheduleAuditAction = "report.schedule.finance_agent_saved";

    internal static string FinanceScheduleAuditCorrelationId(Guid executionId) => $"report-schedule-execution:{executionId:N}";

    internal static FinanceScheduleApprovalState ScheduleApprovalState(ReportSchedule row) =>
        new(row.Id, row.OwnerUserId, row.Version, row.Enabled, Hash(row.DefinitionJson));

    public async Task<FinanceReportScheduleChangeResult> ApplyFinanceScheduleChangeAsync(Guid companyId, Guid actorUserId,
        FinanceReportScheduleChange change, CancellationToken ct)
    {
        await RequireActorAsync(companyId, actorUserId, ct);
        if (change.ApprovalId == Guid.Empty || change.ExecutionId == Guid.Empty || !ReportAgentToolIds.ScheduleWrites.Contains(change.Tool))
            throw new ReportingException("report_schedule_approval_required",
                Text("Approve the proposed schedule change before applying it.", "Godkänn den föreslagna schemaändringen innan den genomförs."));
        var creates = change.Tool == ReportAgentToolIds.CreateSchedule;
        if (creates ? change.ScheduleId is not null || change.ExpectedVersion is not null
            : change.ScheduleId.GetValueOrDefault() == Guid.Empty || change.ExpectedVersion is null or < 1)
            throw new ArgumentException("A saved schedule and its exact version are required for changes.");

        if (change.Settings?.Parameters is { } parameters)
            change = change with { Settings = change.Settings with { Parameters = Normalize(parameters) } };
        var origin = new FinanceScheduleOrigin(change, Hash(JsonSerializer.Serialize(change, Json)));
        var existing = await ReadFinanceScheduleReceiptAsync(companyId, actorUserId, origin, ct);
        if (existing is not null) return existing;

        try
        {
            var before = creates ? null : await GetFinanceScheduleDefinitionAsync(companyId, actorUserId, change.ScheduleId!.Value, ct);
            var request = change.Tool switch
            {
                ReportAgentToolIds.PauseSchedule => before! with { Enabled = false },
                ReportAgentToolIds.ResumeSchedule => before! with { Enabled = true },
                _ => MergeScheduleSettings(before, change.Settings ?? throw new ArgumentException("Report schedule settings are required."))
            };
            if (!FinanceReportRunScope.ContainsReportKeys(request.ReportKeys))
                throw new ReportingException("finance_report_required",
                    Text("Choose only Finance reports for a Finance schedule.", "Välj enbart ekonomirapporter till ett ekonomirapportschema."));
            var saved = await SaveScheduleCoreAsync(companyId, actorUserId, change.ScheduleId,
                request with { ExpectedVersion = change.ExpectedVersion }, origin, ct);
            return new(saved.Id, saved.Version, saved.Enabled, saved.NextRunUtc, origin.RecordedUtc, false);
        }
        catch (Exception ex) when (ex is DbUpdateException || ex is ReportingException { Code: "report_schedule_conflict" })
        {
            var completed = await ReadFinanceScheduleReceiptAsync(companyId, actorUserId, origin, ct);
            if (completed is not null) return completed;
            if (ex is DbUpdateConcurrencyException) throw new ReportingException("report_schedule_conflict",
                Text("The schedule changed. Reload it before proposing the update again.",
                    "Schemat har ändrats. Läs in det igen innan du föreslår uppdateringen på nytt."), true);
            throw;
        }
    }

    private static ReportScheduleRequest MergeScheduleSettings(ReportScheduleRequest? current, FinanceReportScheduleSettings settings)
    {
        var basis = current ?? new ReportScheduleRequest(
            settings.Name ?? throw new ArgumentException("A schedule name is required."),
            settings.ReportKeys ?? throw new ArgumentException("At least one Finance report is required."),
            settings.Parameters ?? new ReportParameters(new Dictionary<string, string>()),
            settings.TimeZoneId ?? throw new ArgumentException("A timezone is required."));
        return basis with
        {
            Name = settings.Name ?? basis.Name,
            ReportKeys = settings.ReportKeys ?? basis.ReportKeys,
            Parameters = settings.Parameters ?? basis.Parameters,
            TimeZoneId = settings.TimeZoneId ?? basis.TimeZoneId,
            DayOfMonth = settings.DayOfMonth ?? basis.DayOfMonth,
            Hour = settings.Hour ?? basis.Hour,
            Minute = settings.Minute ?? basis.Minute,
            BusinessDays = settings.BusinessDays ?? basis.BusinessDays,
            Holidays = settings.Holidays ?? basis.Holidays,
            PeriodPolicy = settings.PeriodPolicy ?? basis.PeriodPolicy,
            Frequency = settings.Frequency ?? basis.Frequency
        };
    }

    private async Task<ReportScheduleRequest> GetFinanceScheduleDefinitionAsync(Guid companyId, Guid actorUserId, Guid scheduleId, CancellationToken ct)
    {
        var row = await db.ReportSchedules.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(
            item => item.CompanyId == companyId && item.OwnerUserId == actorUserId && item.Id == scheduleId, ct)
            ?? throw new KeyNotFoundException();
        var definition = Definition(row);
        if (!FinanceReportRunScope.ContainsReportKeys(definition.ReportKeys)) throw new KeyNotFoundException();
        foreach (var key in definition.ReportKeys) await Provider(key).AuthorizeAsync(companyId, actorUserId, key, ct);
        return definition;
    }

    private async Task<FinanceReportScheduleChangeResult?> ReadFinanceScheduleReceiptAsync(Guid companyId, Guid actorUserId,
        FinanceScheduleOrigin origin, CancellationToken ct)
    {
        var row = await db.AuditEvents.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(item =>
            item.CompanyId == companyId && item.ActorId == actorUserId && item.Action == FinanceScheduleAuditAction &&
            item.CorrelationId == origin.CorrelationId, ct);
        if (row is null) return null;
        if (row.RelatedApprovalRequestId != origin.Change.ApprovalId ||
            row.Metadata.GetValueOrDefault("requestHash") != origin.RequestHash)
            throw new ReportingException("report_schedule_request_conflict",
                Text("This approved request is already linked to a different schedule change.",
                    "Den godkända begäran är redan kopplad till en annan schemaändring."), true);
        var receipt = row.PayloadDiffJson is not null ? JsonSerializer.Deserialize<FinanceScheduleReceipt>(row.PayloadDiffJson, Json) : null;
        if (receipt is null || receipt.Result.ScheduleId.ToString("D") != row.TargetId ||
            !FinanceReportRunScope.ContainsReportKeys(receipt.ReportKeys))
            throw new ReportingException("report_schedule_integrity",
                Text("The saved schedule change could not be verified.", "Den sparade schemaändringen kunde inte verifieras."));
        await GetFinanceScheduleDefinitionAsync(companyId, actorUserId, receipt.Result.ScheduleId, ct);
        foreach (var key in receipt.ReportKeys) await Provider(key).AuthorizeAsync(companyId, actorUserId, key, ct);
        return receipt.Result with { Replayed = true };
    }

    private async Task WriteFinanceScheduleReceiptAsync(Guid companyId, Guid actorUserId, ReportSchedule row,
        FinanceScheduleOrigin origin, CancellationToken ct)
    {
        // The schedule and this receipt commit together. A retried worker returns the recorded outcome,
        // even if the owner subsequently changes the schedule or a report occurrence advances it.
        origin.RecordedUtc = UtcNow;
        var result = new FinanceReportScheduleChangeResult(row.Id, row.Version, row.Enabled, row.NextRunUtc, origin.RecordedUtc, false);
        var snapshot = new FinanceScheduleReceipt(result, Definition(row).ReportKeys, origin.Before);
        await audit.WriteAsync(new(companyId, AuditActorTypes.User, actorUserId, FinanceScheduleAuditAction, "report_schedule", row.Id.ToString("D"),
            row.Enabled ? "enabled" : "paused",
            DataSources: [row.Id.ToString("D")],
            Metadata: new Dictionary<string, string?>
            {
                ["approvalRequestId"] = origin.Change.ApprovalId.ToString("D"),
                ["toolExecutionAttemptId"] = origin.Change.ExecutionId.ToString("D"),
                ["requestHash"] = origin.RequestHash
            },
            CorrelationId: origin.CorrelationId, OccurredUtc: origin.RecordedUtc, PayloadDiffJson: JsonSerializer.Serialize(snapshot, Json)), ct);
    }

    internal sealed record FinanceScheduleApprovalState(Guid Id, Guid OwnerUserId, int Version, bool Enabled, string DefinitionHash);
    internal sealed record FinanceScheduleReceipt(FinanceReportScheduleChangeResult Result, IReadOnlyList<string> ReportKeys,
        FinanceScheduleApprovalState? Before);
    private sealed record FinanceScheduleOrigin(FinanceReportScheduleChange Change, string RequestHash)
    {
        public string CorrelationId => FinanceScheduleAuditCorrelationId(Change.ExecutionId);
        public DateTime RecordedUtc { get; set; }
        public FinanceScheduleApprovalState? Before { get; set; }
    }
}
