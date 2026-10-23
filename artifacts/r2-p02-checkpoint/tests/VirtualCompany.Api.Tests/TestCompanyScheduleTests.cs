using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

public sealed class TestCompanyScheduleTests
{
    internal static string Root(Guid company) => $"/api/test-companies/{company}/schedules";
    internal static async Task<TestCompanyScheduleDto> CreateAsync(HttpClient client, Guid company, TestCompanyScheduleInput input, ScheduleClock clock, string key = "activity", int maximum = 5)
    {
        var capabilities = (await client.GetFromJsonAsync<TestCompanyScheduleCapabilityDto[]>(Root(company) + "/capabilities"))!;
        var identity = capabilities.Single(x => x.Scenario.Key == (input is TestCompanySupplierScheduleInput ? "supplier_bill" : "customer_invoice")).Scenario;
        // The shared CreateTestCompanyRequest fixture explicitly defaults to this timezone.
        var timezone = "Europe/Stockholm";
        var due = clock.GetUtcNow().UtcDateTime.AddMinutes(1);
        var local = TimeZoneInfo.ConvertTimeFromUtc(due, TimeZoneInfo.FindSystemTimeZoneById(timezone));
        var request = new CreateTestCompanyScheduleRequest(key, new(identity, input, DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local), 1,
            new(maximum, 5, clock.GetUtcNow().UtcDateTime, clock.GetUtcNow().UtcDateTime.AddDays(8)), 10));
        return await ReadAsync(await client.PostAsJsonAsync(Root(company), request));
    }
    internal static async Task<TestCompanyScheduleDto> ReadAsync(HttpResponseMessage response)
    { Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync()); return (await response.Content.ReadFromJsonAsync<TestCompanyScheduleDto>())!; }
    internal static Task TickAsync(SupplierBillFactory factory, Guid company) => factory.ExecuteScopeAsync(async scope =>
        await scope.ServiceProvider.GetRequiredService<ITestCompanyScheduleProcessor>().TickAsync(default));
    internal static async Task<TestCompanyScheduleDto> StartAsync(HttpClient c, TestCompanyScheduleDto s) =>
        await ReadAsync(await c.PostAsJsonAsync(Root(s.CompanyId) + $"/{s.Id}/start", new TestCompanyScheduleCommand(s.Version)));
    internal static async Task PopulateAsync(SupplierBillFactory factory, HttpClient c, Guid company)
    {
        var response = await c.PostAsJsonAsync($"/api/test-companies/{company}/populate", TestCompanyPopulationTests.Request());
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        await TestCompanyPopulationTests.DrainAsync(factory, c, (await response.Content.ReadFromJsonAsync<TestCompanyRunDto>())!);
    }
    [Fact]
    public async Task Real_customer_scenario_survives_restart_catches_up_once_and_pause_preserves_business_runs()
    {
        var clock = new ScheduleClock(); using var f = new SupplierBillFactory(clock: clock);
        var (c, company, p) = await TestCompanyCustomerInvoiceTests.SetupAsync(f); using var owner = c;
        var s = await StartAsync(c, await CreateAsync(c, company, new TestCompanyCustomerScheduleInput(p), clock));
        clock.Advance(TimeSpan.FromDays(3)); await TickAsync(f, company); await TickAsync(f, company);
        s = (await c.GetFromJsonAsync<TestCompanyScheduleDto>(Root(company) + $"/{s.Id}"))!;
        Assert.Single(s.Occurrences, x => x.State == "dispatched"); Assert.Equal(2, s.Occurrences.Count(x => x.ReasonCode == "catch_up_bound"));
        var occurrence = s.Occurrences.Single(x => x.RunId != null);
        await TestCompanyCustomerInvoiceTests.DispatchAsync(f, company, occurrence.RunId!.Value);
        var retained = (await c.GetFromJsonAsync<TestCompanyScheduleRunDto>(occurrence.RunPath))!;
        Assert.Equal(occurrence.RunId, retained.Id); Assert.NotEmpty(retained.Records);
        var run = await TestCompanyCustomerInvoiceTests.StateAsync(c, company, occurrence.RunId.Value);
        Assert.Equal("completed", run!.Status); Assert.Equal(p.Count, run.Steps.Count);
        Assert.Equal(p.Seed, run.Parameters.Seed); Assert.Equal(p.IssueDate, run.Parameters.IssueDate);
        s = await ReadAsync(await c.PostAsJsonAsync(Root(company) + $"/{s.Id}/pause", new PauseTestCompanyScheduleRequest(s.Version, true)));
        clock.Advance(TimeSpan.FromDays(1)); await TickAsync(f, company);
        var paused = (await c.GetFromJsonAsync<TestCompanyScheduleDto>(Root(company) + $"/{s.Id}"))!;
        Assert.Equal(s.Occurrences.Count, paused.Occurrences.Count); Assert.Equal("paused", paused.State);
        Assert.Equal("completed", paused.Occurrences.Single(x => x.RunId != null).RunStatus);
        Assert.Equal(0, f.Transport.SendCount);
    }
    [Fact]
    public async Task Supplier_policy_revocation_fails_before_enqueue_and_recovery_reuses_occurrence()
    {
        var clock = new ScheduleClock(); using var f = new SupplierBillFactory(clock: clock);
        var (c, company, p) = await TestCompanySupplierBillTests.SetupAsync(f); using var owner = c;
        await PopulateAsync(f, c, company);
        var s = await StartAsync(c, await CreateAsync(c, company, new TestCompanySupplierScheduleInput(p), clock));
        var policy = (await c.GetFromJsonAsync<TestCompanyPolicyDto>($"/api/test-companies/{company}/policy"))!;
        await TestCompanyPolicyTests.ConfigureAsync(c, company, new(policy.Revision, [], [], []));
        clock.Advance(TimeSpan.FromMinutes(2)); await TickAsync(f, company);
        s = (await c.GetFromJsonAsync<TestCompanyScheduleDto>(Root(company) + $"/{s.Id}"))!;
        var o = Assert.Single(s.Occurrences); Assert.Equal("failed", o.State); Assert.Null(o.RunId); Assert.Equal(0, f.Transport.SendCount);
        var current = (await c.GetFromJsonAsync<TestCompanyPolicyDto>($"/api/test-companies/{company}/policy"))!;
        await TestCompanyPolicyTests.ConfigureAsync(c, company, new(current.Revision, policy.PermittedActions, policy.ApprovedRecipients, policy.ApprovedConnections.Select(x => x.ConnectionId).ToArray()));
        await ReadAsync(await c.PostAsync(Root(company) + $"/{s.Id}/occurrences/{o.Id}/recover", null)); await TickAsync(f, company);
        s = (await c.GetFromJsonAsync<TestCompanyScheduleDto>(Root(company) + $"/{s.Id}"))!;
        Assert.Equal(o.Id, Assert.Single(s.Occurrences).Id); Assert.Equal("dispatched", s.Occurrences[0].State);
        await TestCompanySupplierBillTests.DispatchAsync(f, company, s.Occurrences[0].RunId!.Value);
        Assert.Equal(1, f.Transport.SendCount);
    }
    [Fact]
    public async Task Owner_foreign_version_bounds_and_unavailable_definition_checks_are_enforced_and_reads_are_pure()
    {
        var clock = new ScheduleClock(); using var f = new SupplierBillFactory(clock: clock);
        var (c, company, p) = await TestCompanyCustomerInvoiceTests.SetupAsync(f); using var owner = c;
        var s = await CreateAsync(c, company, new TestCompanyCustomerScheduleInput(p), clock);
        var url = Root(company) + $"/{s.Id}";
        using var foreign = TestCompanyProvisioningTests.Client(f, "foreign-schedule-owner"); foreign.DefaultRequestHeaders.Add("X-Company-Id", company.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await foreign.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await foreign.PostAsJsonAsync(url + "/start", new TestCompanyScheduleCommand(s.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync(url + "/start", new TestCompanyScheduleCommand(s.Version + 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync(Root(company), new CreateTestCompanyScheduleRequest("bad", s.Settings with { Scenario = s.Settings.Scenario with { DefinitionHash = "unknown" } }))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync(Root(company), new CreateTestCompanyScheduleRequest("unbounded", s.Settings with { Limits = s.Settings.Limits with { MaximumOccurrences = 100000 } }))).StatusCode);
        var repeat = await ReadAsync(await c.PostAsJsonAsync(Root(company), new CreateTestCompanyScheduleRequest("activity", s.Settings)));
        Assert.Equal(s.Id, repeat.Id);
        await f.SeedAsync(async db =>
        {
            var count = await db.AuditEvents.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company);
            await c.GetAsync(url); await c.GetAsync(url);
            Assert.Equal(count, await db.AuditEvents.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company));
        });
    }
    [Fact]
    public async Task Lost_dispatch_acknowledgement_recovers_existing_run_and_cancel_only_cancels_unclaimed_work()
    {
        var clock = new ScheduleClock(); var interrupt = new InterruptScheduleAcknowledgement();
        using var f = new SupplierBillFactory(clock: clock, interceptors: [interrupt]);
        var (c, company, p) = await TestCompanyCustomerInvoiceTests.SetupAsync(f); using var owner = c;
        var s = await StartAsync(c, await CreateAsync(c, company, new TestCompanyCustomerScheduleInput(p), clock));
        clock.Advance(TimeSpan.FromMinutes(2)); interrupt.Enabled = true;
        await TickAsync(f, company); // The company poller logs the interrupted acknowledgement and continues other companies.
        var interrupted = (await c.GetFromJsonAsync<TestCompanyScheduleDto>(Root(company) + $"/{s.Id}"))!;
        Assert.Equal("running", Assert.Single(interrupted.Occurrences).State);
        clock.Advance(TimeSpan.FromMinutes(12)); await TickAsync(f, company);
        s = (await c.GetFromJsonAsync<TestCompanyScheduleDto>(Root(company) + $"/{s.Id}"))!;
        Assert.Equal("dispatched", Assert.Single(s.Occurrences).State); Assert.Equal(2, s.Occurrences[0].Attempts);
        await f.SeedAsync(async db => Assert.Single(await db.TestCompanyRuns.IgnoreQueryFilters().Where(x => x.CompanyId == company && x.Kind == "customer_invoice").ToListAsync()));
        await f.SeedAsync(async db => db.TestCompanyScheduleOccurrences.Add(new(company, s.Id, s.Generation, clock.GetUtcNow().UtcDateTime.AddDays(1), DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime.AddDays(1)), 2, null, clock.GetUtcNow().UtcDateTime)));
        s = await ReadAsync(await c.PostAsJsonAsync(Root(company) + $"/{s.Id}/pause", new PauseTestCompanyScheduleRequest(s.Version, true)));
        Assert.Single(s.Occurrences, x => x.State == "cancelled"); Assert.Single(s.Occurrences, x => x.State == "dispatched");
    }
    [Fact]
    public async Task Fence_and_reset_quiesce_preserve_history_and_block_stale_activity()
    {
        var clock = new ScheduleClock(); using var f = new SupplierBillFactory(clock: clock);
        var (c, company, p) = await TestCompanyCustomerInvoiceTests.SetupAsync(f); using var owner = c;
        var s = await StartAsync(c, await CreateAsync(c, company, new TestCompanyCustomerScheduleInput(p), clock));
        await f.ExecuteScopeAsync(async scope =>
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var actor = (await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Role == CompanyMembershipRole.Owner)).UserId!.Value;
            var boundary = scope.ServiceProvider.GetRequiredService<ITestCompanyExecutionBoundary>(); await boundary.FenceAsync(company, 0, actor, default);
            var participant = scope.ServiceProvider.GetServices<ITestCompanyResetParticipant>().Single(x => x.Key == "test_company_schedules");
            var envelope = new TestCompanyExecutionEnvelope(company, 0, actor, "reset"); var reset = Guid.NewGuid();
            await participant.QuiesceAsync(envelope, reset, default); await participant.RecoverAsync(envelope, reset, "preserve_paused_activity", default);
            Assert.True((await participant.PreviewAsync(envelope, default)).Supported);
        });
        clock.Advance(TimeSpan.FromDays(1)); await TickAsync(f, company);
        s = (await c.GetFromJsonAsync<TestCompanyScheduleDto>(Root(company) + $"/{s.Id}"))!;
        Assert.Empty(s.Occurrences); Assert.NotNull(s.QuiescedByResetId);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync(Root(company) + $"/{s.Id}/start", new TestCompanyScheduleCommand(s.Version))).StatusCode);
    }

    [Fact]
    public async Task Company_period_budget_and_lifetime_bounds_cannot_be_reset_by_pause_or_retry()
    {
        var clock = new ScheduleClock(); using var f = new SupplierBillFactory(clock: clock);
        var (c, company, p) = await TestCompanyCustomerInvoiceTests.SetupAsync(f); using var owner = c;
        for (var i = 0; i < 3; i++) await StartAsync(c, await CreateAsync(c, company, new TestCompanyCustomerScheduleInput(p with { Count = 5 }), clock, "limit-" + i, 1));
        clock.Advance(TimeSpan.FromMinutes(2)); await TickAsync(f, company); await TickAsync(f, company);
        var schedules = (await c.GetFromJsonAsync<TestCompanyScheduleDto[]>(Root(company)))!;
        Assert.Equal(2, schedules.SelectMany(x => x.Occurrences).Count(x => x.State == "dispatched"));
        Assert.Single(schedules.SelectMany(x => x.Occurrences), x => x.ReasonCode == "daily_record_limit");
        var complete = schedules.First(x => x.State == "completed");
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync(Root(company) + $"/{complete.Id}/start", new TestCompanyScheduleCommand(complete.Version))).StatusCode);
        var paused = await ReadAsync(await c.PostAsJsonAsync(Root(company) + $"/{complete.Id}/pause", new PauseTestCompanyScheduleRequest(complete.Version, false)));
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync(Root(company) + $"/{paused.Id}/start", new TestCompanyScheduleCommand(paused.Version))).StatusCode);
    }

    [Fact]
    public async Task Scheduled_delivery_still_requires_current_ordinary_approval_and_rejection_never_sends()
    {
        var clock = new ScheduleClock(); using var f = new SupplierBillFactory(clock: clock);
        var (c, company, p) = await TestCompanyCustomerInvoiceTests.SetupAsync(f, true); using var owner = c;
        p = await TestCompanyCustomerInvoiceTests.DeliveryRequestAsync(c, company, p);
        var s = await StartAsync(c, await CreateAsync(c, company, new TestCompanyCustomerScheduleInput(p), clock));
        clock.Advance(TimeSpan.FromMinutes(2)); await TickAsync(f, company);
        s = (await c.GetFromJsonAsync<TestCompanyScheduleDto>(Root(company) + $"/{s.Id}"))!;
        var runId = Assert.Single(s.Occurrences).RunId!.Value;
        await TestCompanyCustomerInvoiceTests.DispatchAsync(f, company, runId);
        var run = await TestCompanyCustomerInvoiceTests.StateAsync(c, company, runId);
        var approval = run.Steps.Single().Records.Single(x => x.RecordType == "approval_request").RecordId;
        Assert.Equal(0, f.Transport.SendCount);
        await TestCompanyCustomerInvoiceTests.ApproveAsync(c, company, approval, "reject");
        await TestCompanyCustomerInvoiceTests.DispatchAsync(f, company, runId);
        Assert.Equal("waiting", (await TestCompanyCustomerInvoiceTests.StateAsync(c, company, runId)).Status);
        Assert.Equal(0, f.Transport.SendCount);
    }

    [Fact]
    public async Task Revoking_initiating_owner_stops_reservation_and_does_not_adopt_another_owner()
    {
        var clock = new ScheduleClock(); using var f = new SupplierBillFactory(clock: clock);
        var (c, company, p) = await TestCompanyCustomerInvoiceTests.SetupAsync(f); using var owner = c;
        var s = await StartAsync(c, await CreateAsync(c, company, new TestCompanyCustomerScheduleInput(p), clock));
        await f.SeedAsync(async db => (await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.Role == CompanyMembershipRole.Owner)).UpdateStatus(CompanyMembershipStatus.Revoked));
        clock.Advance(TimeSpan.FromMinutes(2)); await TickAsync(f, company);
        await f.ExecuteDbContextAsync(async db =>
        {
            var schedule = await db.TestCompanySchedules.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company);
            Assert.Equal("paused", schedule.State); Assert.Equal("schedule_owner_removed", schedule.ReasonCode);
            Assert.Empty(await db.TestCompanyScheduleOccurrences.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync());
        });
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync(Root(company) + $"/{s.Id}")).StatusCode);
    }
}

internal sealed class ScheduleClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance(TimeSpan delta) => now += delta;
}
internal sealed class InterruptScheduleAcknowledgement : SaveChangesInterceptor
{
    public bool Enabled;
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (Enabled && eventData.Context!.ChangeTracker.Entries<TestCompanyScheduleOccurrence>().Any(x => x.Entity.State == "dispatched"))
        { Enabled = false; throw new OperationCanceledException("Controlled acknowledgement interruption"); }
        return ValueTask.FromResult(result);
    }
}
