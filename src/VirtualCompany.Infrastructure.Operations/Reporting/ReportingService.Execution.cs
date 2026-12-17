using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

public sealed partial class ReportingService
{
    private static readonly Meter Meter = new("VirtualCompany.Reporting", "1.0");
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("report.execution.duration", "ms");
    private static readonly Counter<long> Outcomes = Meter.CreateCounter<long>("report.execution.outcomes");

    public async Task ExecuteAsync(Guid companyId, Guid runId, CancellationToken ct)
    {
        var row = await Runs(companyId).SingleOrDefaultAsync(x => x.Id == runId, ct);
        if (row == null) return;
        if (row.TryFailExhausted(UtcNow))
        {
            await UpdateScheduleOutcomeAsync(row, ct);
            await AuditAsync(companyId, row.ActorUserId, "report.failed", row.Id, "report_attempts_exhausted", ct);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); }
            return;
        }
        var token = Guid.NewGuid();
        if (!row.TryClaim(UtcNow, token)) return;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return; }
        var watch = Stopwatch.StartNew();
        try
        {
            await RequireActorAsync(companyId, row.ActorUserId, ct);
            await AuthorizeRunAsync(row, row.ActorUserId, ct);
            var results = new List<ReportResult>();
            foreach (var item in Items(row))
            {
                var result = await Provider(item.ReportKey).GenerateAsync(companyId, row.ActorUserId, item.ReportKey, item.Parameters, ct);
                ValidateResult(item.ReportKey, result);
                results.Add(result);
            }
            await RequireActorAsync(companyId, row.ActorUserId, ct);
            await AuthorizeRunAsync(row, row.ActorUserId, ct);
            var retained = results.Count == 1 ? results[0] : Pack(row, results);
            ValidateResult(row.ReportKey, retained);
            var payload = JsonSerializer.Serialize(retained, Json);
            row.Complete(token, payload, Hash(payload), retained.Blockers.Count > 0, UtcNow);
            await UpdateScheduleOutcomeAsync(row, ct);
            await AuditAsync(companyId, row.ActorUserId, "report.completed", runId, row.Status, ct);
            await db.SaveChangesAsync(ct);
            Outcomes.Add(1, new KeyValuePair<string, object?>("status", row.Status));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); }
        catch (Exception error)
        {
            db.ChangeTracker.Clear();
            row = await Runs(companyId).SingleAsync(x => x.Id == runId, ct);
            if (row.Status != "running" || row.LeaseToken != token) return;
            var retryable = error is TimeoutException or HttpRequestException or DbUpdateException;
            var code = error switch
            {
                UnauthorizedAccessException => "report_authority_revoked",
                ReportingException reporting => reporting.Code,
                ArgumentException => "report_parameters_invalid",
                KeyNotFoundException => "report_source_missing",
                _ => "report_generation_failed"
            };
            var message = error is UnauthorizedAccessException
                ? "Report access changed. Ask an authorized owner to generate a new report."
                : error is ReportingException or ArgumentException ? error.Message
                : "Report generation failed. Review source availability and the report filters before retrying.";
            row.Fail(token, code, message.Length <= 500 ? message : message[..500], retryable, UtcNow);
            logger?.LogWarning("Report {ReportId} failed with {FailureCode} and {FailureType}.", runId, code, error.GetType().Name);
            await UpdateScheduleOutcomeAsync(row, ct);
            await AuditAsync(companyId, row.ActorUserId, "report.failed", runId, code, ct);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); }
            Outcomes.Add(1, new KeyValuePair<string, object?>("status", "failed"));
        }
        finally { Duration.Record(watch.Elapsed.TotalMilliseconds); }
    }

    public async Task DispatchCompletedAsync(Guid companyId, Guid runId, CancellationToken ct)
    {
        var row = await Runs(companyId).SingleOrDefaultAsync(x => x.Id == runId, ct);
        if (row == null) return;
        if (row.TryFailCompletionExhausted(UtcNow))
        {
            await AuditAsync(companyId, row.ActorUserId, "report.completion.dispatched", runId, "exhausted", ct);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); }
            return;
        }
        var token = Guid.NewGuid();
        if (!row.TryClaimCompletion(UtcNow, token)) return;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return; }
        var success = false;
        try
        {
            await RequireActorAsync(companyId, row.ActorUserId, ct);
            await AuthorizeRunAsync(row, row.ActorUserId, ct);
            var detail = Detail(row, []);
            foreach (var handler in completionHandlers) await handler.HandleAsync(companyId, row.ActorUserId, detail, ct);
            await db.SaveChangesAsync(ct);
            success = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) { logger?.LogWarning("Report {ReportId} completion failed with {FailureType}.", runId, error.GetType().Name); }
        db.ChangeTracker.Clear();
        row = await Runs(companyId).SingleAsync(x => x.Id == runId, ct);
        if (row.LeaseToken != token) return;
        row.FinishCompletion(token, success, UtcNow);
        await AuditAsync(companyId, row.ActorUserId, "report.completion.dispatched", runId, success ? "succeeded" : "failed", ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); }
    }

    public async Task QueueScheduleAsync(Guid companyId, Guid scheduleId, CancellationToken ct)
    {
        var schedule = await db.ReportSchedules.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == scheduleId, ct);
        if (schedule is not { Enabled: true, NextRunUtc: not null } || schedule.NextRunUtc > UtcNow) return;
        ReportScheduleRequest definition;
        DateTime occurrence, next;
        DateOnly localDate;
        try
        {
            definition = Definition(schedule);
            (occurrence, next) = ReportScheduleCalendar.LatestDue(definition, schedule.NextRunUtc.Value, UtcNow);
            localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(occurrence, ReportScheduleCalendar.Zone(definition.TimeZoneId)));
        }
        catch (Exception error) when (error is JsonException or ArgumentException or ReportingException)
        {
            schedule.BlockInvalidDefinition();
            await AuditAsync(companyId, schedule.OwnerUserId, "report.schedule.blocked", schedule.Id, "invalid_definition", ct);
            logger?.LogWarning("Report schedule {ScheduleId} was disabled because its definition could not resolve: {FailureType}.", schedule.Id, error.GetType().Name);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); }
            return;
        }
        var items = new List<ExecutionItem>();
        Exception? failure = null;
        try
        {
            await RequireActorAsync(companyId, schedule.OwnerUserId, ct);
            foreach (var key in definition.ReportKeys)
            {
                var provider = Provider(key);
                await provider.AuthorizeAsync(companyId, schedule.OwnerUserId, key, ct);
                var entry = (await provider.GetCatalogAsync(companyId, schedule.OwnerUserId, ct)).Single(x => x.Key == key);
                var keys = entry.Parameters.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
                var selected = new ReportParameters(definition.Parameters.Values.Where(x => keys.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value));
                var parameters = await provider.ResolveScheduledParametersAsync(companyId, schedule.OwnerUserId, key,
                    selected, definition.PeriodPolicy, localDate, ct);
                items.Add(new(key, Normalize(parameters)));
            }
            foreach (var handler in completionHandlers) await handler.ValidateScheduleAsync(companyId, schedule.OwnerUserId, definition, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            failure = error;
            items = definition.ReportKeys.Select(key => new ExecutionItem(key, definition.Parameters)).ToList();
        }
        var json = JsonSerializer.Serialize(items, Json);
        var modules = definition.ReportKeys.Select(key => key.Split('.')[0]).Distinct().ToArray();
        var run = new ReportRun(Guid.NewGuid(), companyId, schedule.OwnerUserId,
            items.Count == 1 ? items[0].ReportKey : "reporting.pack", modules.Length == 1 ? modules[0] : "company",
            definition.Name, $"schedule:{schedule.Id:N}:{schedule.Version}:{occurrence:yyyyMMddHHmm}", Hash(json), json,
            "scheduled", UtcNow, schedule.Id, schedule.DefinitionJson);
        if (failure != null)
        {
            var token = Guid.NewGuid(); run.TryClaim(UtcNow, token);
            run.Fail(token, failure is UnauthorizedAccessException ? "report_authority_revoked" : "report_schedule_blocked",
                "The scheduled report could not resolve its authorized sources. Review the saved filters, period availability and current owner permissions.", false, UtcNow);
        }
        db.ReportRuns.Add(run);
        schedule.Advance(occurrence, next, failure == null ? "queued" : "blocked");
        await AuditAsync(companyId, schedule.OwnerUserId, "report.schedule.dispatched", run.Id, run.Status, ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (!await Runs(companyId).AnyAsync(x => x.IdempotencyKey == run.IdempotencyKey, ct)) throw;
        }
    }

    private static ReportResult Pack(ReportRun row, IReadOnlyList<ReportResult> results) => WithPackContents(new(
        "reporting.pack", row.Title, results.Max(x => x.GeneratedUtc), "retained_management_pack", "report-pack.v1",
        Items(row).First().Parameters, [], [], [], []), results);

    private static ReportResult WithPackContents(ReportResult pack, IReadOnlyList<ReportResult> results) => pack with
    {
        Sections = results.SelectMany(result => result.Sections.Select(section => section with
        { Key = $"{result.ReportKey}.{section.Key}", Title = $"{result.Title} — {section.Title}" })).ToArray(),
        Warnings = results.SelectMany(x => x.Warnings).ToArray(), Blockers = results.SelectMany(x => x.Blockers).ToArray(),
        Sources = results.SelectMany(x => x.Sources).Distinct().ToArray(), NativePayload = JsonSerializer.SerializeToElement(results, Json),
        Charts = results.SelectMany(result => (result.Charts ?? []).Select(chart => chart with
        {
            Key = $"{result.ReportKey}.{chart.Key}", Title = $"{result.Title} — {chart.Title}",
            Series = chart.Series.Select(series => series with
            {
                Points = series.Points.Select(point => point with
                {
                    ValueSource = point.ValueSource is { } value ? value with { SectionKey = $"{result.ReportKey}.{value.SectionKey}" } : null,
                    XSource = point.XSource is { } x ? x with { SectionKey = $"{result.ReportKey}.{x.SectionKey}" } : null
                }).ToArray()
            }).ToArray()
        })).ToArray()
    };

    private async Task UpdateScheduleOutcomeAsync(ReportRun run, CancellationToken ct)
    {
        if (run.ScheduleId == null) return;
        var schedule = await db.ReportSchedules.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == run.CompanyId && x.Id == run.ScheduleId, ct);
        if (schedule?.LastRunUtc is DateTime occurrence &&
            run.IdempotencyKey == $"schedule:{schedule.Id:N}:{schedule.Version}:{occurrence:yyyyMMddHHmm}")
            schedule.RecordOutcome(run.Status);
    }
}
