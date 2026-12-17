using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

public sealed partial class ReportingService
{
    public async Task<IReadOnlyList<ReportScheduleSummary>> GetSchedulesAsync(Guid companyId, Guid actorUserId, CancellationToken ct)
    {
        await RequireActorAsync(companyId, actorUserId, ct);
        var rows = await db.ReportSchedules.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.OwnerUserId == actorUserId)
            .OrderBy(x => x.Name).Take(100).ToListAsync(ct);
        var result = new List<ReportScheduleSummary>();
        foreach (var row in rows)
        {
            try
            {
                var definition = Definition(row);
                foreach (var key in definition.ReportKeys) await Provider(key).AuthorizeAsync(companyId, actorUserId, key, ct);
                result.Add(ScheduleSummary(row));
            }
            catch (UnauthorizedAccessException) { }
        }
        return result;
    }

    public async Task<ReportScheduleSummary> SaveScheduleAsync(Guid companyId, Guid actorUserId, Guid? scheduleId,
        ReportScheduleRequest request, CancellationToken ct)
    {
        await RequireActorAsync(companyId, actorUserId, ct);
        return await SaveScheduleCoreAsync(companyId, actorUserId, scheduleId, request, null, ct);
    }

    private async Task<ReportScheduleSummary> SaveScheduleCoreAsync(Guid companyId, Guid actorUserId, Guid? scheduleId,
        ReportScheduleRequest request, FinanceScheduleOrigin? origin, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 200 || request.ReportKeys is not { Count: >= 1 and <= 20 } ||
            request.ReportKeys.Distinct(StringComparer.Ordinal).Count() != request.ReportKeys.Count ||
            request.DayOfMonth < 1 || request.DayOfMonth > (request.BusinessDays ? 20 : 28) ||
            request.Hour is < 0 or > 23 || request.Minute is < 0 or > 59 || request.Holidays?.Count > 366 ||
            request.PeriodPolicy is not ("previous_month" or "fixed" or "current_day") || request.Frequency is not ("monthly" or "daily"))
            throw new ArgumentException("Supply a report name, unique reports, a valid monthly calendar, and a supported period rule.");
        var parameterKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in request.ReportKeys)
        {
            var provider = Provider(key);
            await provider.AuthorizeAsync(companyId, actorUserId, key, ct);
            var entry = (await provider.GetCatalogAsync(companyId, actorUserId, ct)).SingleOrDefault(x => x.Key == key);
            if (entry is not { CanSchedule: true }) throw new ArgumentException("Every selected report must support scheduling.");
            parameterKeys.UnionWith(entry.Parameters.Select(x => x.Key));
        }
        var normalized = Normalize(request.Parameters);
        if (normalized.Values.Keys.Any(key => !parameterKeys.Contains(key))) throw new ArgumentException("The schedule contains an unsupported report filter.");
        var expectedVersion = request.ExpectedVersion;
        if (request.Enabled)
            foreach (var handler in completionHandlers) await handler.ValidateScheduleAsync(companyId, actorUserId, request, ct);
        request = request with { Parameters = normalized, Name = request.Name.Trim(), ExpectedVersion = null };
        var next = ReportScheduleCalendar.Next(request, UtcNow);
        ReportSchedule row;
        if (scheduleId.HasValue)
        {
            row = await db.ReportSchedules.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId &&
                x.Id == scheduleId && x.OwnerUserId == actorUserId, ct) ?? throw new KeyNotFoundException();
            if (expectedVersion != row.Version)
                throw new ReportingException("report_schedule_conflict", "The schedule changed. Reload before saving.", true);
            if (origin is not null) origin.Before = ScheduleApprovalState(row);
        }
        else
        {
            if (await db.ReportSchedules.IgnoreQueryFilters().CountAsync(x => x.CompanyId == companyId && x.OwnerUserId == actorUserId, ct) >= 100)
                throw new ArgumentException("A user can retain up to 100 report schedules per company.");
            row = new ReportSchedule(origin?.Change.ExecutionId ?? Guid.NewGuid(), companyId, actorUserId);
            db.ReportSchedules.Add(row);
        }
        row.Configure(request.Name, JsonSerializer.Serialize(request, Json), request.Enabled, request.Enabled ? next : null);
        if (origin is null)
            await AuditAsync(companyId, actorUserId, "report.schedule.saved", row.Id, request.Enabled ? "enabled" : "paused", ct);
        else
            await WriteFinanceScheduleReceiptAsync(companyId, actorUserId, row, origin, ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) when (origin is not null)
        {
            db.Entry(row).State = EntityState.Detached;
            foreach (var receipt in db.AuditEvents.Local.Where(item => item.CompanyId == companyId &&
                         item.CorrelationId == origin.CorrelationId && db.Entry(item).State == EntityState.Added).ToArray())
                db.Entry(receipt).State = EntityState.Detached;
            throw;
        }
        catch (DbUpdateConcurrencyException) { throw new ReportingException("report_schedule_conflict", "The schedule changed. Reload before saving.", true); }
        return ScheduleSummary(row);
    }

    internal static ReportScheduleRequest Definition(ReportSchedule row) => JsonSerializer.Deserialize<ReportScheduleRequest>(row.DefinitionJson, Json)
        ?? throw new ReportingException("report_schedule_integrity", "The report schedule definition is unavailable.");
    internal static ReportScheduleSummary ScheduleSummary(ReportSchedule row)
    {
        var d = Definition(row);
        return new(row.Id, row.Name, d.ReportKeys, d.Parameters, d.TimeZoneId, d.DayOfMonth, d.Hour, d.Minute,
            d.BusinessDays, d.Holidays ?? [], d.PeriodPolicy, row.Enabled, row.Version, row.NextRunUtc, row.LastRunUtc, row.LastOutcome, d.Monitor, d.Frequency);
    }
}
