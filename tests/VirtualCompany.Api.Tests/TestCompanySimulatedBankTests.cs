using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Finance;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Api.Tests;

public sealed class TestCompanySimulatedBankTests
{
    [Fact]
    public async Task Multiple_native_accounts_have_distinct_connections_and_independent_binding_revocation()
    {
        using var factory=new TestCompanyPolicyFactory();var(client,result)=await TestCompanyPolicyTests.CreateAsync(factory);using var owner=client;var c=result.CompanyId;
        var firstAccount=await SeedAccountAsync(factory,c);var secondAccount=Guid.NewGuid();
        await factory.SeedAsync(async db=>{var first=await db.CompanyBankAccounts.IgnoreQueryFilters().SingleAsync(x=>x.Id==firstAccount);db.Add(new CompanyBankAccount(secondAccount,c,first.FinanceAccountId,"Second simulation account","Simulated bank","•••• 1940","SEK"));await db.SaveChangesAsync();});
        var first=await ConfigureAsync(owner,c,firstAccount);var second=await ConfigureAsync(owner,c,secondAccount);Assert.NotEqual(first.Id,second.Id);
        await factory.SeedAsync(async db=>{var connections=await db.BankConnections.IgnoreQueryFilters().Where(x=>x.CompanyId==c).ToListAsync();Assert.Equal(2,connections.Select(x=>x.InstitutionId).Distinct().Count());Assert.All(connections,x=>Assert.Equal(SimulatedBankBindingGuard.Institution(x.Id),x.InstitutionId));});
        var input=new InsertSimulatedBankInputsRequest(second.Id,0,[new("second-account-receipt",25,"SEK",DateTime.UtcNow.Date,"SECOND-REF","Fictional customer")]);Assert.True((await owner.PostAsJsonAsync(Root(c)+"/transactions",input)).IsSuccessStatusCode);
        Assert.True((await owner.PostAsync(Root(c)+$"/bindings/{first.Id}/revoke",null)).IsSuccessStatusCode);await RunFeedAsync(factory);
        await factory.SeedAsync(async db=>Assert.Equal(secondAccount,(await db.BankTransactions.IgnoreQueryFilters().SingleAsync(x=>x.CompanyId==c)).BankAccountId));
        var setup=(await owner.GetFromJsonAsync<SimulatedBankSetupDto>(Root(c)))!;Assert.False(setup.Bindings.Single(x=>x.Id==first.Id).Available);Assert.True(setup.Bindings.Single(x=>x.Id==second.Id).Available);
    }
    [Fact]
    public async Task Owner_setup_stable_inputs_restart_feed_and_revocation_are_company_scoped()
    {
        using var factory = new TestCompanyPolicyFactory();
        var (client, result) = await TestCompanyPolicyTests.CreateAsync(factory); using var owner = client;
        var c = result.CompanyId; var account = await SeedAccountAsync(factory, c);
        var binding = await ConfigureAsync(owner, c, account);
        Assert.Equal("simulated", binding.Mode);
        var input = new SimulatedBankInput("receipt:1", 123.45m, "SEK", DateTime.UtcNow.Date, "INVOICE-1", "Fictional customer");
        var request = new InsertSimulatedBankInputsRequest(binding.Id, 0, [input]);
        var first = await owner.PostAsJsonAsync(Root(c) + "/transactions", request); Assert.True(first.IsSuccessStatusCode, await first.Content.ReadAsStringAsync());
        var again = await owner.PostAsJsonAsync(Root(c) + "/transactions", request); Assert.True(again.IsSuccessStatusCode, await again.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Root(c) + "/transactions", request with { Inputs = [input with { Amount = 321 }] })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Root(c) + "/transactions", request with { Inputs = [input with { BusinessKey = "other", Currency = "EUR" }] })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Root(c) + "/transactions", request with { BindingId = Guid.NewGuid() })).StatusCode);
        await RunFeedAsync(factory); await RunFeedAsync(factory);
        using (var scope = factory.Services.CreateScope()) {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            Assert.Single(await db.Set<SimulatedBankTransaction>().IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
            var row = Assert.Single(await db.BankTransactions.IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync()); Assert.Equal(123.45m, row.Amount);
            var guard = scope.ServiceProvider.GetRequiredService<ITestCompanyPaymentRouteGuard>();
            await Assert.ThrowsAsync<TestCompanyException>(() => guard.CheckAsync(c, binding.Id, Guid.NewGuid(), default));
            var provider = scope.ServiceProvider.GetRequiredService<IBankFeedProviderRegistry>().GetRequired(binding.Provider);
            await Assert.ThrowsAsync<TestCompanyException>(() => provider.GetTransactionsAsync(Guid.NewGuid(), SimulatedBankBindingGuard.Consent(binding.Id), new(binding.Fingerprint, null, "simulated", null), new(SimulatedBankBindingGuard.Consent(binding.Id), DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)), DateOnly.FromDateTime(DateTime.UtcNow), "booked", null), default));
            var preview = await scope.ServiceProvider.GetServices<ITestCompanyResetParticipant>().Single(x => x.Key == "finance.simulated-bank").PreviewAsync(new(c, 0, await ActorAsync(db, c), "preview"), default);
            Assert.False(preview.Supported); Assert.Contains("imported_bank_rows_and_postings_require_finance_reset_scope", preview.Blockers);
        }
        using var intruder = TestCompanyProvisioningTests.Client(factory, "intruder"); intruder.DefaultRequestHeaders.Add("X-Company-Id", c.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await intruder.GetAsync(Root(c))).StatusCode);
        Assert.True((await owner.PostAsync(Root(c) + $"/bindings/{binding.Id}/revoke", null)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(Root(c) + "/transactions", request)).StatusCode);
        using var revoked = factory.Services.CreateScope();
        await Assert.ThrowsAsync<TestCompanyException>(() => revoked.ServiceProvider.GetRequiredService<ITestCompanyPaymentRouteGuard>().CheckAsync(c, binding.Id, account, default));
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("rejected")]
    [InlineData("temporary_failure")]
    [InlineData("ambiguous")]
    public async Task Ordinary_approved_payment_executes_once_with_durable_simulated_outcomes(string outcome)
    {
        var clock = new PaymentFeedClock();
        using var factory = new TestCompanyPolicyFactory(clock: clock);
        var (client, result) = await TestCompanyPolicyTests.CreateAsync(factory); using var owner = client;
        var c = result.CompanyId; var account = await SeedAccountAsync(factory, c);
        var binding = await ConfigureAsync(owner, c, account, outcome);
        var batch = await ApprovedBatchAsync(factory, c);
        PaymentBatchExecutionDto queued;
        using (var scope = factory.Services.CreateScope()) {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var service = scope.ServiceProvider.GetRequiredService<IPaymentBatchExecutionService>();
            queued = await service.QueueAsync(new(c, batch.Summary.Id, batch.Summary.Version, binding.Id, account, "execution:1", await ActorAsync(db, c)), default);
            Assert.Equal("Simulated bank — no live funds", queued.ProviderDisplayName);
        }
        async Task Dispatch() { using var scope = factory.Services.CreateScope(); await scope.ServiceProvider.GetRequiredService<IPaymentBatchExecutionDispatcher>().DispatchSubmissionAsync(new(c, queued.Id, "p04"), default); }
        if (outcome == "temporary_failure") await Assert.ThrowsAsync<InvalidOperationException>(Dispatch);
        if (outcome == "completed") {
            using var worker = factory.Services.CreateScope();
            await worker.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>().DispatchPendingAsync(default);
            Assert.NotNull((await worker.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>().PaymentBatchExecutions.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == queued.Id)).ProviderPaymentId);
        } else await Dispatch();
        if (outcome == "ambiguous") {
            using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            Assert.Equal(PaymentExecutionStatuses.ReconciliationRequired, (await db.PaymentBatchExecutions.IgnoreQueryFilters().SingleAsync(x => x.Id == queued.Id)).Status);
            await scope.ServiceProvider.GetRequiredService<IPaymentBatchExecutionDispatcher>().DispatchStatusPollAsync(new(c, queued.Id, "recover"), default);
        }
        await Dispatch();
        // Provider feed rows belong to the approved execution date, which can be a
        // later business day after cutoff. Exercise ingestion on that actual date.
        clock.AdvanceTo(batch.Summary.PlannedExecutionDate);
        await RunFeedAsync(factory);
        using (var scope = factory.Services.CreateScope()) {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var execution = await scope.ServiceProvider.GetRequiredService<IPaymentBatchExecutionService>().GetAsync(new(c, queued.Id), default);
            Assert.Equal(outcome == "rejected" ? PaymentExecutionStatuses.Rejected : PaymentExecutionStatuses.ProviderCompleted, execution!.Status);
            Assert.Single(await db.Set<SimulatedBankPayment>().IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
            Assert.Equal(outcome == "rejected" ? 0 : 1, await db.Payments.IgnoreQueryFilters().CountAsync(x => x.CompanyId == c));
            Assert.Equal(outcome == "rejected" ? 0 : 1, await db.BankTransactions.IgnoreQueryFilters().CountAsync(x => x.CompanyId == c));
            Assert.Equal(0, await db.PaymentBatchSettlements.IgnoreQueryFilters().CountAsync(x => x.CompanyId == c));
            Assert.Empty(factory.Handler.Requests);
            if (outcome != "rejected") {
                scope.ServiceProvider.GetRequiredService<VirtualCompany.Application.Auth.ICompanyContextAccessor>().SetCompanyId(c);
                var bank = await db.BankTransactions.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == c);
                var settled = await scope.ServiceProvider.GetRequiredService<IPaymentBatchExecutionService>().SettleAsync(new(c, queued.Id, execution.Version,
                    bank.Id, bank.SourceVersion, "settlement:1", await ActorAsync(db, c)), default);
                Assert.Equal(PaymentExecutionStatuses.Settled, settled.Status);
                Assert.NotEmpty(settled.Settlement!.LedgerEntryIds);
                Assert.Single(await db.BankTransactionCashLedgerLinks.IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
            }
        }
    }

    [Fact]
    public async Task Fenced_generation_and_missing_approval_refuse_payment_before_adapter_state()
    {
        using var factory = new TestCompanyPolicyFactory(); var (client, result) = await TestCompanyPolicyTests.CreateAsync(factory); using var owner = client;
        var c = result.CompanyId; var account = await SeedAccountAsync(factory, c); var binding = await ConfigureAsync(owner, c, account);
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>(); var actor = await ActorAsync(db, c);
        var batches = scope.ServiceProvider.GetRequiredService<IPaymentBatchService>(); var batch = await batches.CreateAsync(new(c, "Unapproved", DateOnly.FromDateTime(DateTime.UtcNow), "unapproved", actor), default);
        await Assert.ThrowsAsync<PaymentExecutionException>(() => scope.ServiceProvider.GetRequiredService<IPaymentBatchExecutionService>().QueueAsync(new(c, batch.Summary.Id, batch.Summary.Version, binding.Id, account, "deny", actor), default));
        await scope.ServiceProvider.GetRequiredService<ITestCompanyExecutionBoundary>().FenceAsync(c, 0, actor, default);
        await Assert.ThrowsAsync<TestCompanyException>(() => scope.ServiceProvider.GetRequiredService<ITestCompanyPaymentRouteGuard>().CheckAsync(c, binding.Id, account, default));
        Assert.Empty(await db.Set<SimulatedBankPayment>().IgnoreQueryFilters().ToListAsync());
    }

    internal static string Root(Guid company) => $"/api/test-companies/{company}/simulated-bank";

    [Theory]
    [InlineData("completed", false)]
    [InlineData("temporary_failure", false)]
    [InlineData("completed", true)]
    public async Task Worker_restart_recovers_persisted_provider_evidence_without_duplicate_submission(string outcome, bool legacyInstitution)
    {
        using var factory = new TestCompanyPolicyFactory(); var (client, result) = await TestCompanyPolicyTests.CreateAsync(factory); using var owner = client;
        var c = result.CompanyId; var account = await SeedAccountAsync(factory, c); var binding = await ConfigureAsync(owner, c, account, outcome); var batch = await ApprovedBatchAsync(factory, c);
        Guid id;
        using (var scope = factory.Services.CreateScope()) {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>(); var actor = await ActorAsync(db, c);
            var connection=await db.BankConnections.IgnoreQueryFilters().SingleAsync(x=>x.Id==binding.Id);
            if(legacyInstitution){db.Entry(connection).Property(x=>x.InstitutionId).CurrentValue="simulated";await db.SaveChangesAsync();}
            var queued = await scope.ServiceProvider.GetRequiredService<IPaymentBatchExecutionService>().QueueAsync(new(c, batch.Summary.Id, batch.Summary.Version, binding.Id, account, "restart", actor), default); id = queued.Id;
            var native = await db.PaymentBatchExecutions.IgnoreQueryFilters().SingleAsync(x => x.Id == id); native.BeginSubmission(DateTime.UtcNow);
            db.Add(new PaymentExecutionAttempt(Guid.NewGuid(), c, id, 1, PaymentExecutionAttemptOperations.Submit, native.RequestHash, DateTime.UtcNow)); await db.SaveChangesAsync();
            var rows = await db.PaymentInstructions.IgnoreQueryFilters().Where(x => x.CompanyId == c && x.BatchId == batch.Summary.Id && x.IsCurrent).OrderBy(x => x.Sequence).ToListAsync();
            var request = new PaymentProviderSubmissionRequest(c, id, native.BusinessIdempotencyKey, connection.InstitutionId, SimulatedBankBindingGuard.Consent(binding.Id),
                new(binding.Fingerprint, null, "simulated", null), new Uri("https://simulation.invalid"), new Uri("https://simulation.invalid"),
                rows.Select(x => new PaymentProviderInstruction(x.Id, x.ObligationLinkId, x.Sequence, x.ExecutionDate, x.Amount, x.Currency, x.PaymentReference, x.BeneficiaryName, x.Rail, x.Destination, x.ContentHash)).ToArray());
            var provider = scope.ServiceProvider.GetRequiredService<IPaymentInitiationProviderRegistry>().GetRequired(binding.Provider);
            if (outcome == "temporary_failure") await Assert.ThrowsAsync<PaymentProviderOperationException>(() => provider.SubmitAsync(request, default));
            else await provider.SubmitAsync(request, default);
            // End the worker before recording the provider acknowledgement in the native execution.
        }
        async Task Recover() { using var scope = factory.Services.CreateScope(); await scope.ServiceProvider.GetRequiredService<IPaymentBatchExecutionDispatcher>().DispatchSubmissionAsync(new(c, id, null), default); }
        if (outcome == "temporary_failure") { await Assert.ThrowsAsync<InvalidOperationException>(Recover); await Recover(); }
        else {
            await Recover();
            using var scope = factory.Services.CreateScope(); await scope.ServiceProvider.GetRequiredService<IPaymentBatchExecutionDispatcher>().DispatchStatusPollAsync(new(c, id, null), default);
        }
        using var verification = factory.Services.CreateScope(); var data = verification.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        Assert.Equal(PaymentExecutionStatuses.ProviderCompleted, (await data.PaymentBatchExecutions.IgnoreQueryFilters().SingleAsync(x => x.Id == id)).Status);
        Assert.Single(await data.Set<SimulatedBankPayment>().IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
        Assert.Single(await data.Set<SimulatedBankTransaction>().IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
    }

    [Fact]
    public async Task Changed_beneficiary_rejects_queued_payment_and_live_route_is_never_admitted()
    {
        using var factory = new TestCompanyPolicyFactory(); var (client, result) = await TestCompanyPolicyTests.CreateAsync(factory); using var owner = client;
        var c = result.CompanyId; var account = await SeedAccountAsync(factory, c); var binding = await ConfigureAsync(owner, c, account); var batch = await ApprovedBatchAsync(factory, c);
        Guid id;
        using (var scope = factory.Services.CreateScope()) {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>(); var actor = await ActorAsync(db, c);
            var payment = await scope.ServiceProvider.GetRequiredService<IPaymentBatchExecutionService>().QueueAsync(new(c, batch.Summary.Id, batch.Summary.Version, binding.Id, account, "queued", actor), default); id = payment.Id;
            var supplier = await db.FinanceCounterparties.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == c);
            await scope.ServiceProvider.GetRequiredService<IPaymentBatchService>().RegisterBeneficiaryAsync(new(c, "supplier", supplier.Id, supplier.Name, PaymentRails.Bankgiro, "7654321", "•••• 321", "SEK", "changed", new string('b',64), actor), default);
            var live = new BankConnection(Guid.NewGuid(), c, "enable-banking", "live", "Live route", actor, DateTime.UtcNow); db.Add(live); await db.SaveChangesAsync();
            await Assert.ThrowsAsync<TestCompanyException>(() => scope.ServiceProvider.GetRequiredService<ITestCompanyPaymentRouteGuard>().CheckAsync(c, live.Id, account, default));
            Assert.False((await scope.ServiceProvider.GetRequiredService<ITestCompanyExternalActionGuard>().EvaluateDispatchAsync(c, TestCompanyActionKind.UnsupportedExternal, default)).Allowed);
            var liveProvider = scope.ServiceProvider.GetRequiredService<EnableBankingProvider>();
            await Assert.ThrowsAsync<TestCompanyException>(() => liveProvider.GetStatusAsync(c, "foreign-live-payment", default));
            await Assert.ThrowsAsync<TestCompanyException>(() => liveProvider.CancelAsync(c, "foreign-live-payment", default));
            await Assert.ThrowsAsync<TestCompanyException>(() => liveProvider.GetBalancesAsync(c, "live-consent", new("", null, null, null), "live-account", default));
            await Assert.ThrowsAsync<TestCompanyException>(() => liveProvider.StartConsentAsync(new(c, Guid.NewGuid(), "live", "state", new Uri("https://example.invalid"), false, []), default));
        }
        using var worker = factory.Services.CreateScope(); await worker.ServiceProvider.GetRequiredService<IPaymentBatchExecutionDispatcher>().DispatchSubmissionAsync(new(c, id, null), default);
        var data = worker.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        Assert.Equal(PaymentExecutionStatuses.Rejected, (await data.PaymentBatchExecutions.IgnoreQueryFilters().SingleAsync(x => x.Id == id)).Status);
        Assert.Empty(await data.Set<SimulatedBankPayment>().IgnoreQueryFilters().ToListAsync());
    }
    internal static async Task<SimulatedBankBindingDto> ConfigureAsync(HttpClient owner, Guid company, Guid account, string outcome = "completed")
    {
        var response = await owner.PostAsJsonAsync(Root(company) + "/bindings", new ConfigureSimulatedBankRequest(account, 0, "SEK", outcome));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync()); return (await response.Content.ReadFromJsonAsync<SimulatedBankBindingDto>())!;
    }
    internal static async Task<Guid> SeedAccountAsync(TestWebApplicationFactory factory, Guid c)
    {
        var id = Guid.NewGuid();
        await factory.SeedAsync(async db => {
            var cash = new FinanceAccount(Guid.NewGuid(), c, "1930", "Simulated operating cash", FinanceAccountClassValues.Asset, "SEK", 5000, DateTime.UtcNow,
                accountClass: FinanceAccountClassValues.Asset, normalBalance: FinanceNormalBalanceValues.Debit, effectiveFrom: new DateOnly(2026, 1, 1), isPostingEnabled: true);
            db.AddRange(cash, new CompanyBankAccount(id, c, cash.Id, "Simulated account", "Simulated bank", "•••• 1930", "SEK"), new FinanceBalance(Guid.NewGuid(), c, cash.Id, DateTime.UtcNow, 5000, "SEK"));
            var actor = await ActorAsync(db, c); var now = DateTime.UtcNow;
            var payable = new FinanceAccount(Guid.NewGuid(), c, "2440", "Accounts payable", "liability", "SEK", 0, now,
                accountClass: FinanceAccountClassValues.Liability, normalBalance: FinanceNormalBalanceValues.Credit,
                effectiveFrom: new DateOnly(2026,1,1), isPostingEnabled: true, controlAccountRole: AccountingAccountRoleKeys.AccountsPayable);
            var config = new AccountingConfiguration(Guid.NewGuid(), c, "SEK", 1, 1, AccountingPolicyPackDefaults.CountryNeutralPackKey,
                AccountingPolicyPackDefaults.CountryNeutralBankingVersion, new DateOnly(2026,1,1), 2, AccountingRoundingModeValues.AwayFromZero, actor, now);
            config.SetSetupState(AccountingSetupStateValues.Ready, actor, now);
            db.AddRange(payable, config, new AccountingConfigurationAccountRole(Guid.NewGuid(), c, config.Id, AccountingAccountRoleKeys.Bank, cash.Id, now),
                new AccountingConfigurationAccountRole(Guid.NewGuid(), c, config.Id, AccountingAccountRoleKeys.AccountsPayable, payable.Id, now),
                new VoucherSeries(Guid.NewGuid(), c, "B", "Bank", "B", true, now),
                new FiscalPeriod(Guid.NewGuid(), c, "2026", new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc), new DateTime(2027,1,1,0,0,0,DateTimeKind.Utc)));
            await db.SaveChangesAsync();
        }); return id;
    }
    internal static Task<Guid> ActorAsync(VirtualCompanyDbContext db, Guid c) => db.CompanyMemberships.IgnoreQueryFilters().Where(x => x.CompanyId == c && x.Role == CompanyMembershipRole.Owner).Select(x => x.UserId!.Value).FirstAsync();
    internal static async Task RunFeedAsync(TestWebApplicationFactory factory) { using var scope = factory.Services.CreateScope(); await scope.ServiceProvider.GetRequiredService<IBankFeedSynchronizationRunner>().RunDueAsync(default); }
    internal static async Task<PaymentBatchDetailDto> ApprovedBatchAsync(TestWebApplicationFactory factory, Guid c)
    {
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>(); var actor = await ActorAsync(db, c); var approver = Guid.NewGuid(); var now = DateTime.UtcNow;
        var supplier = new FinanceCounterparty(Guid.NewGuid(), c, "Fictional supplies", "supplier", createdUtc: now, updatedUtc: now);
        var bill = new FinanceBill(Guid.NewGuid(), c, supplier.Id, "SIM-1", now, now.AddDays(5), 125, "SEK", "approved", createdUtc: now, updatedUtc: now);
        var proposal = new SupplierInvoicePaymentProposal(Guid.NewGuid(), c, bill.Id, supplier.Id, supplier.Name, 125, "SEK", bill.DueUtc, "SIM-REF-1", actor, now); proposal.MarkReadyForPayment(actor, now, "Ordinary approved bill input");
        db.AddRange(supplier, bill, proposal, new User(approver, $"{approver:N}@example.invalid", "Independent approver", "dev-header", approver.ToString()), new CompanyMembership(Guid.NewGuid(), c, approver, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active)); await db.SaveChangesAsync();
        var service = scope.ServiceProvider.GetRequiredService<IPaymentBatchService>();
        await service.RegisterBeneficiaryAsync(new(c, "supplier", supplier.Id, supplier.Name, PaymentRails.Bankgiro, "1234567", "•••• 567", "SEK", "beneficiary", new string('a',64), actor), default);
        var eligible = (await service.ListEligibleObligationsAsync(new(c), default)).Single(x => x.SourceId == proposal.Id);
        var batch = await service.CreateAsync(new(c, "Simulated approved payment", eligible.RecommendedExecutionDate, "batch", actor), default);
        batch = await service.AddObligationAsync(new(c, batch.Summary.Id, PaymentBatchObligationTypes.SupplierPaymentProposal, proposal.Id, batch.Summary.Version, "add", actor), default);
        batch = await service.ValidateAsync(new(c, batch.Summary.Id, batch.Summary.Version, "validate", actor), default);
        batch = await service.SubmitAsync(new(c, batch.Summary.Id, batch.Summary.Version, "submit", actor), default);
        return await service.ApproveAsync(new(c, batch.Summary.Id, batch.Summary.Version, "Independent approval of simulated payment", "approve", approver), default);
    }
}

internal sealed class PaymentFeedClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => now;
    internal void AdvanceTo(DateOnly date)
    {
        var target = new DateTimeOffset(date.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc));
        if (target > now) now = target;
    }
}

