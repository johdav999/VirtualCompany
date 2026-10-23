using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class TestCompanyCustomerScenarioService(VirtualCompanyDbContext db,
    ICurrentUserCompanyService users, ITestCompanyExecutionBoundary boundary, ITestCompanyBankService bank,
    ITestCompanyPaymentRouteGuard routes, IBankFeedService feed, IFinancePaymentCommandService payments,
    IBankTransactionCommandService reconciliation, ICustomerCollectionsService collections,
    ICompanyOutboxEnqueuer outbox, IAuditEventWriter audit, TimeProvider clock) : ITestCompanyCustomerScenarioService
{
    public const string Kind = "customer_receipt_scenario";
    internal static readonly string[] Scenarios = ["customer_partial_receipt", "customer_full_receipt", "customer_overdue"];
    internal static TestCompanyDefinitionIdentity Definition(string scenario) => new(scenario, 1,
        TestCompanyPopulationTemplateV1.Hash(scenario + "/1;native-issued;simulated-feed;ordinary-allocation;bank-reconciliation;real-date-collections"));
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<TestCompanyCustomerScenarioSetupDto> SetupAsync(Guid companyId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        var invoices = await NativeInvoices(companyId).OrderBy(x => x.DueUtc).Take(100).ToListAsync(ct);
        var policy = await collections.GetPolicyAsync(companyId, ct);
        var binding = await bank.GetAsync(companyId, ct);
        var active = await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.ExecutionLifecycle == "active", ct);
        var invoiceChoices = new List<TestCompanyCustomerScenarioInvoiceDto>();
        foreach (var invoice in invoices) invoiceChoices.Add(new(invoice.Id, invoice.InvoiceNumber, invoice.Currency,
            DateOnly.FromDateTime(invoice.DueUtc), await RemainingAsync(invoice, ct), InvoicePath(invoice.Id)));
        var open = invoiceChoices.Any(x => x.RemainingBalance > 0);
        var accountingReady = await db.AccountingConfigurations.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.SetupState == "ready", ct);
        var receiptReady = binding.Bindings.Any(x => x.Available && !x.Revoked && invoiceChoices.Any(i => i.Currency == x.Currency && i.RemainingBalance > 0)) && accountingReady;
        var overdueReady = policy?.Stages.Count > 0 && invoiceChoices.Any(x => x.RemainingBalance > 0 && x.DueDate < Today);
        return new(Today, Scenarios.Select(x => new TestCompanyCustomerScenarioChoiceDto(Definition(x), active && open && (x == "customer_overdue" ? overdueReady : receiptReady),
                !active ? "test_company_generation_fenced" : !open ? "native_issued_invoice_required" : x == "customer_overdue" ? overdueReady ? "ordinary_collection_policy_ready" : "overdue_invoice_and_collection_policy_required" : receiptReady ? "simulated_receipt_ready" : "simulated_binding_and_accounting_required")).ToArray(),
            invoiceChoices, binding, policy?.Stages.Count > 0);
    }

    public async Task<TestCompanyCustomerScenarioRunDto> StartAsync(Guid companyId, RunTestCompanyCustomerScenarioRequest request, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct); var p = Normalize(request);
        return await boundary.ExecuteAsync(new(companyId, p.Generation, actor, "customer-scenario-command:" + p.IdempotencyKey,
            TestCompanyExecutionContext.Current?.CompanyId == companyId ? TestCompanyExecutionContext.Current.OccurrenceId : null), "generation", async token =>
        {
            var id = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                await LockGenerationAsync(companyId, token);
                await RequireOwnerAsync(companyId, actor, token); await CurrentGenerationAsync(companyId, p.Generation, token);
                var key = TestCompanyExecutionContext.Current?.OccurrenceId is not null ? p.IdempotencyKey : "customer-scenario:" + p.IdempotencyKey;
                var fingerprint = TestCompanyPopulationTemplateV1.Hash(JsonSerializer.Serialize(p, Json));
                var existing = await db.TestCompanyRuns.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.ExecutionGeneration == p.Generation && x.IdempotencyKey == key, token);
                if (existing is not null)
                {
                    if (existing.Kind != Kind || existing.RequestFingerprint != fingerprint) throw Error("customer_scenario_conflict", "This key belongs to different parameters. Resume the original run.");
                    await tx.CommitAsync(token); return existing.Id;
                }
                if (p.BusinessDate != Today) throw Error("customer_scenario_business_date", "Use today's UTC business date. Historical aging is available through ordinary collections; scenario inputs never change the execution clock.");
                var invoice = await RequireInvoiceAsync(companyId, p.InvoiceId, token);
                var remaining = await RemainingAsync(invoice, token);
                if (remaining <= 0) throw Error("customer_scenario_no_balance", "Select an issued invoice with an outstanding balance.");
                if (p.Scenario == "customer_partial_receipt" && p.Receipts.Sum(x => x.Amount) >= remaining)
                    throw Error("customer_scenario_partial_amount", "A partial receipt must leave an open balance. Select the full receipt scenario for full settlement or overpayment review.");
                var r = new TestCompanyRun(Guid.NewGuid(), companyId, Kind, p.Scenario + "/1", key, fingerprint,
                    JsonSerializer.Serialize(p, Json), actor, false, invoice.Currency);
                r.BindGeneration(p.Generation); r.PinDefinition(Definition(p.Scenario).DefinitionHash);
                db.TestCompanyRuns.Add(r);
                if (p.Scenario == "customer_overdue")
                {
                    if (DateOnly.FromDateTime(invoice.DueUtc) >= Today) throw Error("customer_scenario_not_overdue", "Select an invoice whose real due date has passed.");
                    if (await collections.GetPolicyAsync(companyId, token) is not { Stages.Count: > 0 }) throw Error("customer_scenario_policy_missing", "Configure the ordinary collection policy and stages first.");
                    r.Steps.Add(new(companyId, r.Id, "overdue_follow_up", 0));
                }
                else
                {
                    var setup = await bank.GetAsync(companyId, token);
                    var b = setup.Bindings.SingleOrDefault(x => x.Id == p.BindingId && x.Generation == p.Generation && x.Available && !x.Revoked)
                        ?? throw Error("customer_scenario_binding_unavailable", "Configure a current simulated bank binding in this company first.");
                    if (b.Currency != invoice.Currency) throw Error("customer_scenario_currency_mismatch", "The invoice and simulated account currencies must match.");
                    var customer = await db.FinanceCounterparties.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && x.Id == invoice.CounterpartyId).Select(x => x.Name).SingleAsync(token);
                    var inputs = p.Receipts.Select((x, i) => new SimulatedBankInput(ReceiptKey(r, i), x.Amount, x.Currency,
                        p.BusinessDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), x.Reference, customer.Length > 200 ? customer[..200] : customer)).ToArray();
                    var inserted = await bank.InsertAsync(companyId, new(b.Id, p.Generation, inputs), token);
                    for (var i = 0; i < inputs.Length; i++)
                    {
                        var s = new TestCompanyRunStep(companyId, r.Id, "receipt_" + i, i);
                        Add(s, "simulated_bank_transaction", inserted.Single(x => x.BusinessKey == inputs[i].BusinessKey).Id);
                        Add(s, "finance_invoice", invoice.Id); r.Steps.Add(s);
                    }
                }
                Add(r.Steps.First(), "finance_invoice", invoice.Id);
                Queue(r, "start"); await AuditAsync(r, "company.test_customer_scenario_requested", "A finite customer scenario was queued using native invoice and ordinary Finance evidence. Receipts are simulated.", token);
                await db.SaveChangesAsync(token); await tx.CommitAsync(token); return r.Id;
            });
            return await ProjectAsync(await LoadAsync(companyId, id, token), token);
        }, ct);
    }

    public async Task<TestCompanyCustomerScenarioRunDto> GetAsync(Guid companyId, Guid runId, CancellationToken ct)
    { await OwnerAsync(companyId, ct); return await ProjectAsync(await LoadAsync(companyId, runId, ct), ct); }
    public async Task<IReadOnlyList<TestCompanyCustomerScenarioRunDto>> ListAsync(Guid companyId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        var rows = await Runs(companyId).AsNoTracking().Include(x => x.Steps).ThenInclude(x => x.Records).OrderByDescending(x => x.CreatedUtc).Take(50).ToListAsync(ct);
        var result = new List<TestCompanyCustomerScenarioRunDto>(); foreach (var r in rows) result.Add(await ProjectAsync(r, ct)); return result;
    }
    public async Task<TestCompanyCustomerScenarioRunDto> ResumeAsync(Guid companyId, Guid runId, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct); var r = await LoadAsync(companyId, runId, ct);
        return await boundary.ExecuteAsync(new(companyId, r.ExecutionGeneration, actor, "customer-scenario-resume:" + r.Id), "generation", async token =>
        {
            if (r.Status is not ("completed" or "failed")) { Queue(r, "resume:" + clock.GetUtcNow().ToUnixTimeSeconds() / 5); await db.SaveChangesAsync(token); }
            return await ProjectAsync(r, token);
        }, ct);
    }

    internal async Task ValidateScheduleAsync(TestCompanyExecutionEnvelope e, RunTestCompanyCustomerScenarioRequest request, CancellationToken ct)
    {
        var p = Normalize(request);
        await RequireOwnerAsync(e.CompanyId, e.ActorUserId, ct);
        if (p.Generation != e.Generation) throw Error("customer_scenario_generation_mismatch", "Use the current schedule generation.");
        var invoice = await RequireInvoiceAsync(e.CompanyId, p.InvoiceId, ct);
        if (await RemainingAsync(invoice, ct) <= 0) throw Error("customer_scenario_no_balance", "The scheduled invoice has no open balance.");
        if (p.Scenario == "customer_overdue")
        {
            if (await collections.GetPolicyAsync(e.CompanyId, ct) is not { Stages.Count: > 0 }) throw Error("customer_scenario_policy_missing", "Configure ordinary collection stages first.");
        }
        else
        {
            var b = await db.Set<SimulatedBankBinding>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == e.CompanyId && x.Id == p.BindingId && x.Generation == e.Generation, ct)
                ?? throw Error("customer_scenario_binding_unavailable", "Select a current company simulation binding.");
            await routes.CheckAsync(e.CompanyId, b.Id, b.AccountId, ct);
            if (b.Currency != invoice.Currency || p.Receipts.Any(x => x.Currency != b.Currency)) throw Error("customer_scenario_currency_mismatch", "Use the bound account and invoice currency.");
        }
    }

    private IQueryable<TestCompanyRun> Runs(Guid companyId) => db.TestCompanyRuns.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && x.Kind == Kind);
    private async Task<TestCompanyRun> LoadAsync(Guid companyId, Guid id, CancellationToken ct) => await Runs(companyId).Include(x => x.Steps).ThenInclude(x => x.Records).SingleOrDefaultAsync(x => x.Id == id, ct)
        ?? throw Error("customer_scenario_not_found", "The customer scenario was not found in this company.");
    private IQueryable<FinanceInvoice> NativeInvoices(Guid companyId) => db.FinanceInvoices.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && x.SourceDraftId != null && x.PostingStatus == "booked" && x.DocumentKind == "invoice" && x.Amount > 0 &&
        db.IssuedStatutoryDocuments.IgnoreQueryFilters().Any(d => d.CompanyId == companyId && d.SourceRecordId == x.Id) &&
        db.CustomerInvoiceAccountingProfiles.IgnoreQueryFilters().Any(a => a.CompanyId == companyId && a.InvoiceId == x.Id && a.LedgerEntryId != null));
    private async Task<FinanceInvoice> RequireInvoiceAsync(Guid companyId, Guid id, CancellationToken ct) => await NativeInvoices(companyId).SingleOrDefaultAsync(x => x.Id == id, ct)
        ?? throw Error("customer_scenario_invoice_unavailable", "Select a native-issued, booked customer invoice in this company. Create and approve it through ordinary invoice commands first.");
    private async Task<Guid> OwnerAsync(Guid companyId, CancellationToken ct)
    { var user = await users.GetCurrentUserAsync(ct) ?? throw new UnauthorizedAccessException(); await RequireOwnerAsync(companyId, user.Id, ct); return user.Id; }
    private async Task RequireOwnerAsync(Guid companyId, Guid actor, CancellationToken ct)
    {
        if (!await db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.UserId == actor && x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct)) throw new UnauthorizedAccessException();
        if (!await db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.IsTestCompany && !x.IsDemoTenant, ct)) throw Error("customer_scenario_test_company_required", "A persistent test company is required.");
    }
    private async Task CurrentGenerationAsync(Guid c, long g, CancellationToken ct)
    {
        if (!await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == c && x.ExecutionGeneration == g && x.ExecutionLifecycle == "active", ct))
            throw Error("customer_scenario_generation_unavailable", "This generation is obsolete or fenced. Use a fresh company if reset is blocked.");
    }
    private Task LockGenerationAsync(Guid c, CancellationToken ct) => !db.Database.IsSqlServer() ? Task.CompletedTask : db.Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource={"test-company-generation:" + c.ToString("D")}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000; IF @r < 0 THROW 51000, 'Customer scenario generation is busy.', 1;", ct);
    private void Queue(TestCompanyRun r, string key, DateTime? at = null) => outbox.Enqueue(r.CompanyId, TestCompanyCustomerScenarioRequestedMessage.Topic,
        new TestCompanyCustomerScenarioRequestedMessage(r.CompanyId, r.Id, r.ExecutionGeneration), r.CorrelationId, at, $"customer-scenario:{r.Id:N}:{key}");
    private Task AuditAsync(TestCompanyRun r, string action, string message, CancellationToken ct) => audit.WriteAsync(new(r.CompanyId, AuditActorTypes.User, r.ActorUserId, action, "test_company_run", r.Id.ToString(),
        r.Status == "failed" ? AuditEventOutcomes.Failed : AuditEventOutcomes.Succeeded, message, ["native_invoice", "simulated_bank", "ordinary_reconciliation"],
        new Dictionary<string, string?> { ["runId"] = r.Id.ToString(), ["generation"] = r.ExecutionGeneration.ToString(), ["status"] = r.Status }, r.CorrelationId), ct);
    private static void Add(TestCompanyRunStep s, string type, Guid id) { if (!s.Records.Any(x => x.RecordType == type && x.RecordId == id)) s.Records.Add(new(s.CompanyId, s.RunId, s.Key, type, id, "customer_receipt_scenario")); }
    private static string ReceiptKey(TestCompanyRun r, int index) => $"customer:{r.Id:N}:{index}";
    private static RunTestCompanyCustomerScenarioRequest Parameters(TestCompanyRun r) => JsonSerializer.Deserialize<RunTestCompanyCustomerScenarioRequest>(r.ParametersJson, Json)!;
    private static string InvoicePath(Guid id) => "/finance/invoices/" + id;
    private Task<decimal> RemainingAsync(FinanceInvoice invoice, CancellationToken ct) => collections.GetOpenBalanceAsync(invoice.CompanyId, invoice.Id, clock.GetUtcNow().UtcDateTime, ct);
    private static TestCompanyException Error(string code, string message) => new(code, message);
    private static RunTestCompanyCustomerScenarioRequest Normalize(RunTestCompanyCustomerScenarioRequest p)
    {
        if (string.IsNullOrWhiteSpace(p.IdempotencyKey) || p.IdempotencyKey.Trim().Length > 100 || p.Generation < 0 || !Scenarios.Contains(p.Scenario) || p.InvoiceId == Guid.Empty || p.Receipts is null)
            throw Error("customer_scenario_invalid", "Select a supported version-1 customer scenario, an invoice, generation and a bounded request key.");
        if (p.Scenario == "customer_overdue" ? p.BindingId != null || p.Receipts.Count != 0 : p.BindingId is null || p.BindingId == Guid.Empty || p.Receipts.Count is < 1 or > 5)
            throw Error("customer_scenario_invalid", "Receipts require a binding and 1–5 inputs; overdue follow-up requires no receipt inputs.");
        if (p.Receipts.Any(x => x is null || x.Amount is <= 0 or > 1000000 || decimal.Round(x.Amount, 2) != x.Amount || x.Currency is not { Length: 3 } || string.IsNullOrWhiteSpace(x.Reference) || x.Reference.Length > 200))
            throw Error("customer_scenario_invalid", "Use positive receipts with at most two decimals, bounded amounts, a currency and a reference.");
        return p with { IdempotencyKey = p.IdempotencyKey.Trim().ToLowerInvariant(), Receipts = p.Receipts.ToArray() };
    }
}
