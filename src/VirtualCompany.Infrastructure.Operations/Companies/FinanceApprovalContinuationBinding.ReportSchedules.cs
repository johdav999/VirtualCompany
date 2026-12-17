using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Operations.Reporting;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Companies;

internal static partial class FinanceApprovalContinuationBinding
{
    private static async Task<JsonArray?> BuildReportScheduleTargetsAsync(
        VirtualCompanyDbContext db, ToolExecutionAttempt attempt, CancellationToken ct)
    {
        if (!ReportAgentToolIds.ScheduleWrites.Contains(attempt.ToolName)) return null;
        if (attempt.ToolName == ReportAgentToolIds.CreateSchedule) return [];
        var scheduleId = ReadGuid(attempt.RequestPayload, "scheduleId");
        var row = await db.ReportSchedules.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == attempt.CompanyId && item.Id == scheduleId, ct);
        if (row is null) return new(CreateTarget("report_schedule", scheduleId, null));
        if (!FinanceReportRunScope.ContainsReportKeys(ReportingService.Definition(row).ReportKeys))
            return new(CreateTarget("report_schedule", scheduleId, null));

        var current = ReportingService.ScheduleApprovalState(row);
        // A retry after an atomic save validates against the exact state from before that
        // save. The action service still checks present access and the original request hash.
        if (attempt.ApprovalRequestId is Guid approvalId)
        {
            var correlation = ReportingService.FinanceScheduleAuditCorrelationId(attempt.Id);
            var payload = await db.AuditEvents.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == attempt.CompanyId && item.ActorId == row.OwnerUserId &&
                    item.CorrelationId == correlation && item.Action == ReportingService.FinanceScheduleAuditAction &&
                    item.RelatedApprovalRequestId == approvalId && item.RelatedToolExecutionAttemptId == attempt.Id &&
                    item.TargetId == row.Id.ToString())
                .Select(item => item.PayloadDiffJson)
                .SingleOrDefaultAsync(ct);
            if (payload is not null &&
                JsonSerializer.Deserialize<ReportingService.FinanceScheduleReceipt>(payload, ReportingService.Json) is { Before: { } before } &&
                before.Id == row.Id && before.OwnerUserId == row.OwnerUserId)
                current = before;
        }
        return new(CreateTarget("report_schedule", scheduleId, current));
    }
}
