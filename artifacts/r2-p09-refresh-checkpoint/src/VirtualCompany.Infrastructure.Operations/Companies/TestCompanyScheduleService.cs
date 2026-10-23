using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

public sealed class TestCompanyScheduleService(VirtualCompanyDbContext db, ICurrentUserCompanyService users,
    IEnumerable<ITestCompanyScheduledScenario> handlers, IEnumerable<ITestCompanyScenarioDescriptor> descriptors,
    IEnumerable<ITestCompanyScenarioExecutor<PopulateTestCompanyRequest, TestCompanyRunDto>> templates,
    IAuditEventWriter audit, TimeProvider clock) : ITestCompanyScheduleService
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static TestCompanyException Invalid(string code, string message) => new(code, message);
    internal static string BusinessKey(TestCompanySchedule schedule, TestCompanyScheduleOccurrence occurrence) =>
        $"schedule:{schedule.Id:N}:{schedule.Generation}:{occurrence.DueUtc.Ticks}";
    internal static TestCompanyScheduleInput Input(TestCompanySchedule schedule) => JsonSerializer.Deserialize<TestCompanyScheduleInput>(schedule.InputJson, Json)!;
    internal static TestCompanyDefinitionIdentity Identity(TestCompanySchedule s) => new(s.ScenarioKey, s.ScenarioVersion, s.ScenarioHash);
    internal static IReadOnlyList<(DateOnly LocalDate, DateTime DueUtc)> Slots(TestCompanySchedule s) =>
        TestCompanyScheduleCadence.Slots(s.FirstDate, s.LocalTime, s.EveryDays, s.StartsUtc, s.EndsUtc, s.Timezone);
    internal static ITestCompanyScheduledScenario Handler(IEnumerable<ITestCompanyScheduledScenario> handlers, TestCompanyDefinitionIdentity identity)
    {
        var matching = handlers.Where(x => x.Identity == identity).ToArray();
        return matching.Length == 1 ? matching[0] : throw Invalid("schedule_scenario_unavailable", "The pinned scenario version is unavailable. Retain this schedule and select an implemented version for new activity.");
    }
    internal static void VerifyTemplate(IEnumerable<ITestCompanyScenarioExecutor<PopulateTestCompanyRequest, TestCompanyRunDto>> templates, TestCompanySchedule s)
    {
        if (templates.Count(x => x.Identity == new TestCompanyDefinitionIdentity(s.TemplateKey, s.TemplateVersion, s.TemplateHash)) != 1)
            throw Invalid("schedule_template_unavailable", "The pinned population template definition is unavailable. Preserve this schedule for inspection.");
    }
    public async Task<IReadOnlyList<TestCompanyScheduleCapabilityDto>> CapabilitiesAsync(Guid companyId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        return handlers.Select(h => new TestCompanyScheduleCapabilityDto(h.Identity,
            descriptors.Any(d => d.Capability.Key == h.Identity.Key && d.Capability.Version == h.Identity.Version && d.Capability.Available),
            "input_readiness_checked_on_create_start_and_execution")).ToArray();
    }
    public async Task<IReadOnlyList<TestCompanyScheduleDto>> ListAsync(Guid companyId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        var rows = await db.TestCompanySchedules.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId).OrderByDescending(x => x.CreatedUtc).Take(100).ToListAsync(ct);
        var result = new List<TestCompanyScheduleDto>();
        foreach (var row in rows) result.Add(await MapAsync(row, ct));
        return result;
    }
    public async Task<TestCompanyScheduleDto> GetAsync(Guid companyId, Guid scheduleId, CancellationToken ct)
    { await OwnerAsync(companyId, ct); return await MapAsync(await LoadAsync(companyId, scheduleId, ct), ct); }

    public async Task<TestCompanyScheduleRunDto> GetRunAsync(Guid companyId, Guid scheduleId, Guid occurrenceId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        var id = await db.TestCompanyScheduleOccurrences.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && x.ScheduleId == scheduleId && x.Id == occurrenceId).Select(x => x.RunId).SingleOrDefaultAsync(ct);
        var run = id is null ? null : await db.TestCompanyRuns.IgnoreQueryFilters().AsNoTracking().Include(x => x.Steps).ThenInclude(x => x.Records).SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct);
        if (run is null) throw Invalid("schedule_not_found", "No generated run is retained for this occurrence.");
        return new(run.Id, run.Kind, run.Status, run.Steps.SelectMany(x => x.Records).Select(x => new TestCompanyRunRecordDto(x.RecordType, x.RecordId, x.Purpose)).ToArray());
    }

    public async Task<TestCompanyScheduleDto> CreateAsync(Guid companyId, CreateTestCompanyScheduleRequest request, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct);
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > 128 || request.Settings is null)
            throw Invalid("schedule_input_invalid", "Supply a request key of at most 128 characters and schedule settings.");
        var fingerprint = TestCompanyPopulationTemplateV1.Hash(JsonSerializer.Serialize(request.Settings, Json));
        var id = await MutateAsync(companyId, async () =>
        {
            await RequireOwnerAsync(db, companyId, actor, ct);
            var existing = await db.TestCompanySchedules.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.IdempotencyKey == request.IdempotencyKey, ct);
            if (existing is not null)
            {
                if (existing.RequestFingerprint != fingerprint || existing.ActorUserId != actor) throw Invalid("schedule_request_conflict", "Recover the original schedule request.");
                return existing.Id;
            }
            var profile = await ActiveProfileAsync(companyId, ct);
            if (await db.TestCompanySchedules.IgnoreQueryFilters().CountAsync(x => x.CompanyId == companyId && x.Generation == profile.ExecutionGeneration, ct) >= 10)
                throw Invalid("schedule_company_limit", "At most ten schedules are supported per company generation.");
            var population = await db.TestCompanyRuns.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && x.ExecutionGeneration == profile.ExecutionGeneration && x.Kind == "population" && x.Status == "completed").OrderByDescending(x => x.CreatedUtc).FirstOrDefaultAsync(ct)
                ?? throw Invalid("schedule_population_required", "Complete a supported test-company population before scheduling activity.");
            var parts = population.TemplateVersion.Split('/');
            if (parts.Length != 2 || !int.TryParse(parts[1], out var templateVersion)) throw Invalid("schedule_template_unavailable", "The populated template identity is unavailable.");
            var template = templates.Select(x => x.Identity).SingleOrDefault(x => x.Key == parts[0] && x.Version == templateVersion)
                ?? throw Invalid("schedule_template_unavailable", "The populated template definition is unavailable.");
            var timezone = await db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId).Select(x => x.Timezone).SingleAsync(ct) ?? "UTC";
            var s = new TestCompanySchedule(Guid.NewGuid(), companyId, actor, profile.ExecutionGeneration, request.IdempotencyKey,
                fingerprint, timezone, parts[0], templateVersion, template.DefinitionHash, clock.GetUtcNow().UtcDateTime);
            await ConfigureAsync(s, request.Settings, ct);
            db.TestCompanySchedules.Add(s); await AuditAsync(s, actor, "created", ct); return s.Id;
        }, ct);
        return await GetAsync(companyId, id, ct);
    }
    public async Task<TestCompanyScheduleDto> UpdateAsync(Guid companyId, Guid scheduleId, UpdateTestCompanyScheduleRequest request, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct);
        await MutateAsync(companyId, async () =>
        {
            var s = await LoadAsync(companyId, scheduleId, ct); CheckVersion(s, request.ExpectedVersion);
            await RequireOwnerAsync(db, companyId, actor, ct); await CheckGenerationAsync(s, ct);
            if (s.State != "paused" || await db.TestCompanyScheduleOccurrences.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.ScheduleId == scheduleId, ct))
                throw Invalid("schedule_update_locked", "Only a paused schedule with no occurrence history can be edited. Create a new bounded schedule to change retained definitions.");
            await ConfigureAsync(s, request.Settings, ct); await AuditAsync(s, actor, "updated", ct); return true;
        }, ct);
        return await GetAsync(companyId, scheduleId, ct);
    }
    public async Task<TestCompanyScheduleDto> StartAsync(Guid companyId, Guid scheduleId, TestCompanyScheduleCommand request, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct);
        await MutateAsync(companyId, async () =>
        {
            var s = await LoadAsync(companyId, scheduleId, ct); CheckVersion(s, request.ExpectedVersion);
            await RequireOwnerAsync(db, companyId, actor, ct); await RequireOwnerAsync(db, companyId, s.ActorUserId, ct); await CheckGenerationAsync(s, ct);
            if (s.QuiescedByResetId is not null || s.ReservedOccurrences >= s.MaximumOccurrences || s.NextDueUtc is null || s.EndsUtc < clock.GetUtcNow().UtcDateTime)
                throw Invalid("schedule_exhausted", "This schedule is quiesced or its finite window/limit has ended. Create a new schedule.");
            await ValidateHandlerAsync(s, Input(s), ct);
            s.SetState("active", clock.GetUtcNow().UtcDateTime); await AuditAsync(s, actor, "started", ct); return true;
        }, ct);
        return await GetAsync(companyId, scheduleId, ct);
    }
    public async Task<TestCompanyScheduleDto> PauseAsync(Guid companyId, Guid scheduleId, PauseTestCompanyScheduleRequest request, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct);
        await MutateAsync(companyId, async () =>
        {
            var s = await LoadAsync(companyId, scheduleId, ct); CheckVersion(s, request.ExpectedVersion); await RequireOwnerAsync(db, companyId, actor, ct);
            s.SetState("paused", clock.GetUtcNow().UtcDateTime, request.CancelReservedOccurrences ? "pause_cancel_reserved" : "pause_drain_reserved");
            if (request.CancelReservedOccurrences)
                foreach (var o in await db.TestCompanyScheduleOccurrences.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && x.ScheduleId == scheduleId && x.State == "reserved").ToListAsync(ct))
                    o.Finish("cancelled", "cancelled_before_dispatch", clock.GetUtcNow().UtcDateTime);
            await AuditAsync(s, actor, "paused", ct); return true;
        }, ct);
        return await GetAsync(companyId, scheduleId, ct);
    }
    public async Task<TestCompanyScheduleDto> RecoverAsync(Guid companyId, Guid scheduleId, Guid occurrenceId, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct);
        await MutateAsync(companyId, async () =>
        {
            var s = await LoadAsync(companyId, scheduleId, ct); await RequireOwnerAsync(db, companyId, actor, ct); await CheckGenerationAsync(s, ct);
            if (s.QuiescedByResetId is not null) throw Invalid("schedule_quiesced", "Reset-quiesced activity cannot resume.");
            var o = await db.TestCompanyScheduleOccurrences.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.ScheduleId == scheduleId && x.Id == occurrenceId, ct)
                ?? throw Invalid("schedule_not_found", "The occurrence was not found in this company.");
            if (o.State is "failed" or "recovery_required" || o.State == "running" && o.ClaimExpiresUtc <= clock.GetUtcNow().UtcDateTime)
            { o.Finish("reserved", "owner_requested_recovery", clock.GetUtcNow().UtcDateTime); await AuditAsync(s, actor, "recovery_requested", ct); }
            else if (o.State != "dispatched") throw Invalid("schedule_recovery_unavailable", "Only failed or expired occurrences can recover. Active claims must drain; cancelled occurrences stay cancelled.");
            return true;
        }, ct);
        return await GetAsync(companyId, scheduleId, ct);
    }
    private async Task ConfigureAsync(TestCompanySchedule s, TestCompanyScheduleSettings p, CancellationToken ct)
    {
        if (p?.Scenario is null || p.Input is null || p.Limits is null) throw Invalid("schedule_input_invalid", "Scenario, parameters and finite limits are required.");
        var l = p.Limits; var now = clock.GetUtcNow().UtcDateTime;
        if (l.StartsUtc.Kind != DateTimeKind.Utc || l.EndsUtc.Kind != DateTimeKind.Utc || l.StartsUtc < now.AddMinutes(-5) || l.StartsUtc > now.AddDays(90) ||
            l.MaximumOccurrences is < 1 or > TestCompanyScheduleCadence.MaximumOccurrences || l.MaximumRecordsPerOccurrence is < 1 or > TestCompanyScheduleCadence.MaximumRecordsPerRun ||
            p.MaximumRecordsPerDay is < 1 or > TestCompanyScheduleCadence.MaximumRecordsPerDay)
            throw Invalid("schedule_bounds_invalid", "Use UTC bounds starting now or within 90 days, at most 90 occurrences, 5 records per run and 10 records per local day.");
        IReadOnlyList<(DateOnly LocalDate, DateTime DueUtc)> slots;
        try
        {
            var localStart = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(l.StartsUtc, TimeZoneInfo.FindSystemTimeZoneById(s.Timezone)));
            if (p.FirstDate < localStart || p.FirstDate > localStart.AddDays(90)) throw new ArgumentException();
            slots = TestCompanyScheduleCadence.Slots(p.FirstDate, p.LocalTime, p.EveryDays, l.StartsUtc, l.EndsUtc, s.Timezone);
        }
        catch (Exception ex) when (ex is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
        { throw Invalid("schedule_cadence_invalid", "Select a valid company timezone, first date, 1–30 day cadence and a window of at most 90 days."); }
        if (slots.Count == 0) throw Invalid("schedule_cadence_invalid", "The selected cadence has no occurrence in the UTC window.");
        var handler = Handler(handlers, p.Scenario); var count = handler.RecordCount(p.Input);
        if (count < 1 || count > l.MaximumRecordsPerOccurrence || count > p.MaximumRecordsPerDay)
            throw Invalid("schedule_record_limit", "Scenario record count exceeds the per-run or per-day bound.");
        var json = JsonSerializer.Serialize(p.Input, Json);
        if (json.Length > 16000) throw Invalid("schedule_input_invalid", "Scenario parameters exceed the supported size.");
        s.Configure(p.Scenario.Key, p.Scenario.Version, p.Scenario.DefinitionHash, json, p.FirstDate, p.LocalTime, p.EveryDays,
            l.StartsUtc, l.EndsUtc, l.MaximumOccurrences, l.MaximumRecordsPerOccurrence, p.MaximumRecordsPerDay, count, slots[0].DueUtc, now);
        await ValidateHandlerAsync(s, p.Input, ct);
    }
    private async Task ValidateHandlerAsync(TestCompanySchedule s, TestCompanyScheduleInput input, CancellationToken ct)
    {
        VerifyTemplate(templates, s);
        if (!descriptors.Any(x => x.Capability.Key == s.ScenarioKey && x.Capability.Version == s.ScenarioVersion && x.Capability.Available))
            throw Invalid("schedule_scenario_unavailable", "This scenario is not currently available.");
        await Handler(handlers, Identity(s)).ValidateAsync(new(s.CompanyId, s.Generation, s.ActorUserId, "schedule-validation"), input, ct);
    }
    internal static async Task RequireOwnerAsync(VirtualCompanyDbContext db, Guid companyId, Guid actor, CancellationToken ct)
    {
        if (!await db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.UserId == actor && x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct)) throw new UnauthorizedAccessException();
        if (!await db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.IsTestCompany && !x.IsDemoTenant, ct))
            throw Invalid("schedule_test_company_required", "Schedules require a persistent test company.");
    }
    private async Task<Guid> OwnerAsync(Guid companyId, CancellationToken ct)
    { var actor = (await users.GetCurrentUserAsync(ct))?.Id ?? throw new UnauthorizedAccessException(); await RequireOwnerAsync(db, companyId, actor, ct); return actor; }
    private Task<TestCompanySchedule> LoadAsync(Guid companyId, Guid id, CancellationToken ct) => LoadCoreAsync(companyId, id, ct);
    private async Task<TestCompanySchedule> LoadCoreAsync(Guid companyId, Guid id, CancellationToken ct) =>
        await db.TestCompanySchedules.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct)
        ?? throw Invalid("schedule_not_found", "The schedule was not found in this company.");
    private async Task<TestCompanyProfile> ActiveProfileAsync(Guid companyId, CancellationToken ct)
    {
        var p = await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId, ct);
        if (p is null || p.ExecutionLifecycle != "active") throw Invalid("schedule_generation_fenced", "The current generation is unavailable or fenced.");
        return p;
    }
    private async Task CheckGenerationAsync(TestCompanySchedule s, CancellationToken ct)
    { if ((await ActiveProfileAsync(s.CompanyId, ct)).ExecutionGeneration != s.Generation) throw Invalid("schedule_stale_generation", "This retained schedule belongs to an earlier generation."); }
    private static void CheckVersion(TestCompanySchedule s, long version)
    { if (s.Version != version) throw Invalid("schedule_version_conflict", "The schedule changed. Reload it before issuing another command."); }
    private Task<T> MutateAsync<T>(Guid companyId, Func<Task<T>> action, CancellationToken ct) => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
    {
        db.ChangeTracker.Clear(); await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await TestCompanyScheduleLock.AcquireAsync(db, companyId, ct);
        var value = await action(); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return value;
    });
    private Task AuditAsync(TestCompanySchedule s, Guid actor, string verb, CancellationToken ct) => audit.WriteAsync(new(s.CompanyId, "user", actor,
        "company.test_schedule_" + verb, "test_company_schedule", s.Id.ToString(), "succeeded", "Bounded test activity " + verb + ". Accepted business actions are not recalled.",
        Metadata: new Dictionary<string, string?> { ["generation"] = s.Generation.ToString(), ["state"] = s.State, ["version"] = s.Version.ToString() }), ct);
    private async Task<TestCompanyScheduleDto> MapAsync(TestCompanySchedule s, CancellationToken ct)
    {
        var occurrences = await db.TestCompanyScheduleOccurrences.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == s.CompanyId && x.ScheduleId == s.Id).OrderByDescending(x => x.DueUtc).ToListAsync(ct);
        var ids = occurrences.Where(x => x.RunId != null).Select(x => x.RunId!.Value).ToArray();
        var runs = await db.TestCompanyRuns.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == s.CompanyId && ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        return new(s.Id, s.CompanyId, s.Generation, s.Version, s.State, s.Timezone, new(s.TemplateKey, s.TemplateVersion, s.TemplateHash),
            new(Identity(s), Input(s), s.FirstDate, s.LocalTime, s.EveryDays, new(s.MaximumOccurrences, s.MaximumRecordsPerOccurrence, DateTime.SpecifyKind(s.StartsUtc, DateTimeKind.Utc), DateTime.SpecifyKind(s.EndsUtc, DateTimeKind.Utc)), s.MaximumRecordsPerDay),
            s.NextDueUtc is { } next ? DateTime.SpecifyKind(next, DateTimeKind.Utc) : null, s.ReservedOccurrences, s.ReasonCode, s.QuiescedByResetId,
            occurrences.Select(o => new TestCompanyScheduleOccurrenceDto(o.Id, DateTime.SpecifyKind(o.DueUtc, DateTimeKind.Utc), o.LocalDate, o.State, o.RecordCount, o.Attempts,
                o.RunId, o.RunId is not null ? $"/api/test-companies/{s.CompanyId}/schedules/{s.Id}/occurrences/{o.Id}/run" : null, o.RunId is { } r && runs.TryGetValue(r, out var run) ? run.Status : null, o.ReasonCode,
                o.ClaimExpiresUtc is { } expiry ? DateTime.SpecifyKind(expiry, DateTimeKind.Utc) : null)).ToArray());
    }
}
