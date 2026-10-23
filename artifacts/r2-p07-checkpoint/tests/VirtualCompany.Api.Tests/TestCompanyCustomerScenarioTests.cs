using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Finance;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

public sealed class TestCompanyCustomerScenarioTests
{
    internal static string Root(Guid c) => $"/api/test-companies/{c}/customer-scenarios";
    internal static async Task<(HttpClient Client, Guid Company, Guid Invoice, Guid Binding)> SetupAsync(SupplierBillFactory f)
    {
        var (owner, c, p) = await TestCompanyCustomerInvoiceTests.SetupAsync(f, true);
        p = await TestCompanyCustomerInvoiceTests.DeliveryRequestAsync(owner, c, p);
        var run = await TestCompanyCustomerInvoiceTests.QueueAsync(owner, c, p);
        await TestCompanyCustomerInvoiceTests.DispatchAsync(f, c, run.Id);
        var state = await TestCompanyCustomerInvoiceTests.StateAsync(owner, c, run.Id);
        var approval = state.Steps.Single().Records.Single(x => x.RecordType == "approval_request").RecordId;
        await TestCompanyCustomerInvoiceTests.ApproveAsync(owner, c, approval);
        await TestCompanyCustomerInvoiceTests.DispatchAsync(f, c, run.Id);
        state = await TestCompanyCustomerInvoiceTests.StateAsync(owner, c, run.Id);
        var invoice = state.Steps.Single().Records.Single(x => x.RecordType == "finance_invoice").RecordId;
        var accountId = Guid.NewGuid();
        await f.SeedAsync(async db =>
        {
            var bankRole = await db.AccountingConfigurationAccountRoles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == c && x.RoleKey == AccountingAccountRoleKeys.Bank);
            db.Add(new CompanyBankAccount(accountId, c, bankRole.FinanceAccountId, "Customer scenario bank", "Simulated bank", "•••• 1930", "SEK"));
            db.Add(new VoucherSeries(Guid.NewGuid(), c, "B", "Bank postings", "B", true, DateTime.UtcNow));
        });
        var binding = await TestCompanySimulatedBankTests.ConfigureAsync(owner, c, accountId);
        Assert.Equal(0, f.Transport.SendCount);
        return (owner, c, invoice, binding.Id);
    }
    internal static RunTestCompanyCustomerScenarioRequest Request(Guid invoice, Guid binding, string scenario = "customer_partial_receipt", decimal amount = 100) =>
        new("receipt-1", 0, scenario, invoice, DateOnly.FromDateTime(DateTime.UtcNow), binding, [new(amount, "SEK", "TEST-2026-000001")]);
    internal static async Task<RunTestCompanyCustomerScenarioRequest> ExactRequestAsync(HttpClient owner, Guid c, Guid invoice, Guid binding, string scenario = "customer_partial_receipt", decimal amount = 100)
    {
        var setup = (await owner.GetFromJsonAsync<TestCompanyCustomerScenarioSetupDto>(Root(c) + "/setup"))!;
        var native = Assert.Single(setup.Invoices, x => x.Id == invoice);
        Assert.True(setup.Scenarios.Single(x => x.Identity.Key == scenario).Available);
        return Request(invoice, binding, scenario, amount) with { Receipts = [new(amount, native.Currency, native.Number)] };
    }
    internal static async Task<TestCompanyCustomerScenarioRunDto> QueueAsync(HttpClient owner, Guid c, RunTestCompanyCustomerScenarioRequest p)
    {
        var response = await owner.PostAsJsonAsync(Root(c), p);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TestCompanyCustomerScenarioRunDto>())!;
    }
    internal static Task DispatchAsync(TestWebApplicationFactory f, Guid c, Guid r) => f.ExecuteScopeAsync(async scope =>
        await scope.ServiceProvider.GetRequiredService<ITestCompanyCustomerScenarioDispatcher>().ProcessAsync(new(c, r, 0), default));
    internal static async Task FeedThenPostAsync(TestWebApplicationFactory f, Guid c, Guid r)
    {
        await DispatchAsync(f, c, r); await TestCompanySimulatedBankTests.RunFeedAsync(f); await DispatchAsync(f, c, r);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Approved_native_invoice_receipts_post_and_reconcile_once_with_actual_balance(bool full)
    {
        using var f = new SupplierBillFactory(); var (client, c, invoice, binding) = await SetupAsync(f); using var owner = client;
        var p = await ExactRequestAsync(owner, c, invoice, binding, full ? "customer_full_receipt" : "customer_partial_receipt");
        if (full) p = p with { Receipts = [p.Receipts[0], p.Receipts[0] with { Amount = 150 }] };
        var r = await QueueAsync(owner, c, p);
        Assert.Equal(r.Id, (await QueueAsync(owner, c, p)).Id);
        await FeedThenPostAsync(f, c, r.Id); await DispatchAsync(f, c, r.Id);
        var state = (await owner.GetFromJsonAsync<TestCompanyCustomerScenarioRunDto>(Root(c) + "/" + r.Id))!;
        Assert.Equal("completed", state.Status); Assert.Equal(full ? 0 : 150, state.RemainingBalance);
        Assert.Equal("simulated", state.Mode);
        Assert.Contains(state.Steps.SelectMany(x => x.Records), x => x.Type == "approval_request");
        Assert.Contains(state.Steps.SelectMany(x => x.Records), x => x.Type == "ledger_entry");
        await f.SeedAsync(async db =>
        {
            Assert.Equal(full ? 2 : 1, await db.Payments.IgnoreQueryFilters().CountAsync(x => x.CompanyId == c));
            Assert.Equal(full ? 2 : 1, await db.PaymentAllocations.IgnoreQueryFilters().CountAsync(x => x.CompanyId == c));
            var bankRows = await db.BankTransactions.IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync();
            Assert.All(bankRows, x => Assert.Equal(x.Amount, x.ReconciledAmount));
            Assert.Equal(full ? 250 : 100, bankRows.Sum(x => x.Amount));
            var allocations = await db.PaymentAllocations.IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync();
            Assert.All(allocations, x => Assert.NotNull(x.SettlementLedgerEntryId));
            Assert.Equal(full ? "paid" : "partially_paid", (await db.FinanceInvoices.IgnoreQueryFilters().SingleAsync(x => x.Id == invoice)).SettlementStatus);
        });
        Assert.Equal(0, f.Transport.SendCount);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Root(c), p with { Receipts = [p.Receipts[0] with { Amount = 1 }] })).StatusCode);
    }

    [Theory]
    [InlineData("reference")]
    [InlineData("overpayment")]
    [InlineData("underpayment")]
    public async Task Ordinary_mismatch_and_amount_handling_preserves_truthful_outcome(string failure)
    {
        using var f = new SupplierBillFactory(); var (client, c, invoice, binding) = await SetupAsync(f); using var owner = client;
        var p = await ExactRequestAsync(owner, c, invoice, binding, "customer_full_receipt", failure == "overpayment" ? 251 : 100);
        if (failure == "reference") p = p with { Receipts = [p.Receipts[0] with { Reference = "ANOTHER-INVOICE" }] };
        var r = await QueueAsync(owner, c, p); await FeedThenPostAsync(f, c, r.Id);
        var state = (await owner.GetFromJsonAsync<TestCompanyCustomerScenarioRunDto>(Root(c) + "/" + r.Id))!;
        Assert.Equal("waiting", state.Status); Assert.Equal(failure == "underpayment" ? 150 : 250, state.RemainingBalance);
        Assert.Contains(state.Steps, x => x.Decision == (failure == "reference" ? "receipt_match_required" : failure == "underpayment" ? "underpayment" : "ordinary_reconciliation_review_required"));
        await f.SeedAsync(async db => Assert.Equal(failure == "underpayment" ? 1 : 0, await db.Payments.IgnoreQueryFilters().CountAsync(x => x.CompanyId == c)));
        Assert.Equal(0, f.Transport.SendCount);
    }

    [Fact]
    public async Task Receipt_checkpoint_rollback_recovers_without_duplicate_payment_or_posting()
    {
        using var f = new SupplierBillFactory(interceptors: [new InterruptReceiptCheckpoint()]); var (client, c, invoice, binding) = await SetupAsync(f); using var owner = client;
        var p = await ExactRequestAsync(owner, c, invoice, binding); var r = await QueueAsync(owner, c, p);
        await DispatchAsync(f, c, r.Id); await TestCompanySimulatedBankTests.RunFeedAsync(f);
        await Assert.ThrowsAsync<OperationCanceledException>(() => DispatchAsync(f, c, r.Id));
        await f.SeedAsync(async db => Assert.Empty(await db.Payments.IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync()));
        await DispatchAsync(f, c, r.Id); await DispatchAsync(f, c, r.Id);
        var state = (await owner.GetFromJsonAsync<TestCompanyCustomerScenarioRunDto>(Root(c) + "/" + r.Id))!;
        Assert.Equal(150, state.RemainingBalance); Assert.Equal("completed", state.Status);
    }
    internal sealed class InterruptReceiptCheckpoint : SaveChangesInterceptor
    {
        private int fired;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData e, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (e.Context!.ChangeTracker.Entries<TestCompanyRunRecord>().Any(x => x.State == EntityState.Added && x.Entity.RecordType == "payment_allocation") && Interlocked.Exchange(ref fired, 1) == 0)
                throw new OperationCanceledException("Stopped before atomic receipt checkpoint commit.");
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Overdue_uses_real_dates_and_policy_prepares_follow_up_without_email_permission()
    {
        using var f = new SupplierBillFactory(); var (client, c, invoice, _) = await SetupAsync(f); using var owner = client;
        await TestCompanyPolicyTests.ConfigureAsync(owner, c, new(1, [], [], []));
        await f.ExecuteScopeAsync(async scope =>
        {
            using var tenant = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(c);
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>(); var actor = await TestCompanySimulatedBankTests.ActorAsync(db, c);
            await scope.ServiceProvider.GetRequiredService<ICustomerCollectionsService>().UpsertPolicyAsync(new(c, null, 0, 0, "en", true, false, false, [new(1, 1, "email", "gentle", true)], actor), default);
        });
        var p = new RunTestCompanyCustomerScenarioRequest("overdue", 0, "customer_overdue", invoice, DateOnly.FromDateTime(DateTime.UtcNow), null, []);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Root(c), p with { BusinessDate = p.BusinessDate.AddDays(100) })).StatusCode);
        var r = await QueueAsync(owner, c, p); await DispatchAsync(f, c, r.Id); await DispatchAsync(f, c, r.Id);
        var state = (await owner.GetFromJsonAsync<TestCompanyCustomerScenarioRunDto>(Root(c) + "/" + r.Id))!;
        Assert.Equal("completed", state.Status); Assert.Equal(250, state.RemainingBalance);
        Assert.Contains(state.Steps, x => x.Decision == "follow_up_prepared");
        await f.SeedAsync(async db =>
        {
            Assert.Single(await db.CustomerReminderDrafts.IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
            Assert.Empty(await db.CustomerReminderDeliveries.IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
        });
        await f.ExecuteScopeAsync(async scope =>
        {
            using var tenant = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(c);
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var draft = await db.CustomerReminderDrafts.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == c);
            var actor = await TestCompanySimulatedBankTests.ActorAsync(db, c);
            var blocked = await Assert.ThrowsAsync<CustomerCollectionException>(() => scope.ServiceProvider.GetRequiredService<ICustomerCollectionsService>()
                .SendReminderAsync(new(c, draft.Id, draft.Version, draft.SourceHash, "unapproved-send", actor), default));
            Assert.Equal(CustomerCollectionReasonCodes.ApprovalRequired, blocked.ReasonCode);
        });
        Assert.Equal(0, f.Transport.SendCount);
    }

    [Fact]
    public async Task Foreign_records_revoked_generation_and_nonowners_are_refused_and_reset_is_blocked()
    {
        using var f = new SupplierBillFactory(); var (client, c, invoice, binding) = await SetupAsync(f); using var owner = client;
        var p = await ExactRequestAsync(owner, c, invoice, binding);
        var (foreignClient, foreignCompany) = await TestCompanyPolicyTests.CreateAsync(f, "foreign-p07-owner"); using var foreignOwner = foreignClient;
        Assert.Equal(HttpStatusCode.Conflict, (await foreignOwner.PostAsJsonAsync(Root(foreignCompany.CompanyId), p)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await foreignOwner.GetAsync(Root(foreignCompany.CompanyId) + "/" + Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Root(c), p with { InvoiceId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Root(c), p with { BindingId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Root(c), p with { Generation = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Root(c), p with { Receipts = [p.Receipts[0] with { Currency = "EUR" }] })).StatusCode);
        var r = await QueueAsync(owner, c, p);
        using var intruder = TestCompanyProvisioningTests.Client(f, "p07-intruder"); intruder.DefaultRequestHeaders.Add("X-Company-Id", c.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await intruder.GetAsync(Root(c))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await intruder.PostAsJsonAsync(Root(c), p)).StatusCode);
        using var scope = f.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>(); var actor = await TestCompanySimulatedBankTests.ActorAsync(db, c);
        var preview = await scope.ServiceProvider.GetServices<ITestCompanyResetParticipant>().Single(x => x.Key == "finance.customer-receipts").PreviewAsync(new(c, 0, actor, "preview"), default);
        Assert.False(preview.Supported); Assert.Contains(preview.Blockers, x => x.Contains("fresh_company"));
        await owner.PostAsync(TestCompanySimulatedBankTests.Root(c) + $"/bindings/{binding}/revoke", null);
        await DispatchAsync(f, c, r.Id);
        Assert.Equal(250, (await owner.GetFromJsonAsync<TestCompanyCustomerScenarioRunDto>(Root(c) + "/" + r.Id))!.RemainingBalance);
        await scope.ServiceProvider.GetRequiredService<ITestCompanyExecutionBoundary>().FenceAsync(c, 0, actor, default);
        await Assert.ThrowsAsync<TestCompanyException>(() => DispatchAsync(f, c, r.Id));
    }

    [Fact]
    public async Task Scheduled_receipt_recovers_lost_acknowledgement_using_the_original_run_key()
    {
        var clock = new ScheduleClock(); var interrupt = new InterruptScheduleAcknowledgement();
        using var f = new SupplierBillFactory(clock: clock, interceptors: [interrupt]);
        var (client, c, invoice, binding) = await SetupAsync(f); using var owner = client;
        var p = await ExactRequestAsync(owner, c, invoice, binding);
        var capabilities = (await owner.GetFromJsonAsync<TestCompanyScheduleCapabilityDto[]>(TestCompanyScheduleTests.Root(c) + "/capabilities"))!;
        var definition = capabilities.Single(x => x.Scenario.Key == p.Scenario).Scenario;
        var local = TimeZoneInfo.ConvertTimeFromUtc(clock.GetUtcNow().UtcDateTime.AddMinutes(1), TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm"));
        var request = new CreateTestCompanyScheduleRequest("scheduled-receipt", new(definition, new TestCompanyCustomerReceiptScheduleInput(p), DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local), 1,
            new(1, 5, clock.GetUtcNow().UtcDateTime, clock.GetUtcNow().UtcDateTime.AddDays(2)), 5));
        var schedule = await TestCompanyScheduleTests.ReadAsync(await owner.PostAsJsonAsync(TestCompanyScheduleTests.Root(c), request));
        schedule = await TestCompanyScheduleTests.StartAsync(owner, schedule);
        clock.Advance(TimeSpan.FromMinutes(2)); interrupt.Enabled = true;
        await TestCompanyScheduleTests.TickAsync(f, c);
        clock.Advance(TimeSpan.FromMinutes(12)); await TestCompanyScheduleTests.TickAsync(f, c);
        schedule = (await owner.GetFromJsonAsync<TestCompanyScheduleDto>(TestCompanyScheduleTests.Root(c) + "/" + schedule.Id))!;
        var occurrence = Assert.Single(schedule.Occurrences);
        Assert.Equal("dispatched", occurrence.State); Assert.Equal(2, occurrence.Attempts); Assert.NotNull(occurrence.RunId);
        await FeedThenPostAsync(f, c, occurrence.RunId.Value);
        var state = (await owner.GetFromJsonAsync<TestCompanyCustomerScenarioRunDto>(Root(c) + "/" + occurrence.RunId))!;
        Assert.Equal(150, state.RemainingBalance);
        await f.SeedAsync(async db =>
        {
            var run = Assert.Single(await db.TestCompanyRuns.IgnoreQueryFilters().Where(x => x.CompanyId == c && x.Kind == "customer_receipt_scenario").ToListAsync());
            Assert.Equal($"schedule:{schedule.Id:N}:0:{occurrence.DueUtc.Ticks}", run.IdempotencyKey);
            Assert.Single(await db.Set<SimulatedBankTransaction>().IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
        });
    }

    [Fact]
    public async Task Durable_outbox_dispatch_and_exhausted_instruction_recovery_are_visible_without_query_writes()
    {
        var clock = new ScheduleClock(); using var f = new SupplierBillFactory(clock: clock);
        var (client, c, invoice, binding) = await SetupAsync(f); using var owner = client;
        // This test exercises receipt dispatch only; the R1 fixture's separate
        // PDF/email run is accepted by its own suite and must not be sent here.
        await f.SeedAsync(async db =>
        {
            foreach (var row in await db.CompanyOutboxMessages.IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync()) row.MarkProcessed();
        });
        var p = await ExactRequestAsync(owner, c, invoice, binding); var run = await QueueAsync(owner, c, p);
        await f.SeedAsync(async db => (await db.CompanyOutboxMessages.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == c && x.Topic == TestCompanyCustomerScenarioRequestedMessage.Topic)).MarkDiscarded("Controlled exhausted dispatch."));
        var state = (await owner.GetFromJsonAsync<TestCompanyCustomerScenarioRunDto>(Root(c) + "/" + run.Id))!;
        Assert.Equal("waiting", state.Status); Assert.Contains(state.Steps, x => x.Decision == "dispatch_recovery_required");
        await f.SeedAsync(async db =>
        {
            var count = await db.AuditEvents.IgnoreQueryFilters().CountAsync(x => x.CompanyId == c);
            await owner.GetAsync(Root(c) + "/setup"); await owner.GetAsync(Root(c));
            Assert.Equal(count, await db.AuditEvents.IgnoreQueryFilters().CountAsync(x => x.CompanyId == c));
        });
        Assert.Equal(HttpStatusCode.Accepted, (await owner.PostAsync(Root(c) + "/" + run.Id + "/resume", null)).StatusCode);
        Task Outbox() => f.ExecuteScopeAsync(async scope => await scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>().DispatchPendingAsync(default));
        await Outbox(); await TestCompanySimulatedBankTests.RunFeedAsync(f);
        // Ordinary outbox due times use the real clock. Resume queues an immediate
        // instruction; changing the test clock does not time-travel dispatch.
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Accepted, (await owner.PostAsync(Root(c) + "/" + run.Id + "/resume", null)).StatusCode);
        await Outbox();
        state = (await owner.GetFromJsonAsync<TestCompanyCustomerScenarioRunDto>(Root(c) + "/" + run.Id))!;
        Assert.Equal("completed", state.Status); Assert.Equal(150, state.RemainingBalance); Assert.Equal(0, f.Transport.SendCount);
    }
}
