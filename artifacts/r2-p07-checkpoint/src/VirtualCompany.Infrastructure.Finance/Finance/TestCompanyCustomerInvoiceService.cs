using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Workflows;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Finance;

// Coordinates the existing Finance lifecycle. Each owning command commits its operation key before
// the run records its result, so replay recovers a lost checkpoint without repeating business work.
public sealed class TestCompanyCustomerInvoiceService(VirtualCompanyDbContext db,
    ICurrentUserCompanyService users, ICustomerInvoiceDraftService drafts, ICustomerInvoiceDeliveryService delivery,
    ICompanyOutboxEnqueuer outbox, IAuditEventWriter audit, IDistributedLockProvider locks,
    IAccountingPolicyPackResolver packs, TimeProvider clock, ITestCompanyExecutionBoundary execution) : ITestCompanyCustomerInvoiceService, ITestCompanyCustomerInvoiceDispatcher
{
    public const string Kind = "customer_invoice";
    public const string Topic = "company.test_customer_invoice.requested";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public async Task<TestCompanyCustomerInvoiceSetupDto> SetupAsync(Guid companyId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        var company = await db.Companies.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == companyId, ct);
        var customers = await db.FinanceCounterparties.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && x.CounterpartyType == "customer" && x.MergedIntoCounterpartyId == null).OrderBy(x => x.Name).Select(x => new TestCompanyInvoiceChoiceDto(x.Id, x.Name)).ToListAsync(ct);
        var senders = await db.MailboxConnections.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && x.Purpose == MailboxPurpose.Finance && x.Provider == MailboxProvider.StandardEmail && x.Status == MailboxConnectionStatus.Active && x.CapabilityFlags.HasFlag(MailboxCapability.SendMessages)).Select(x => new TestCompanyInvoiceChoiceDto(x.Id, x.EmailAddress)).ToListAsync(ct);
        var series = await db.StatutoryDocumentSeries.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && x.IsActive && x.DocumentType == CustomerInvoiceDraftDocumentTypes.Invoice).Select(x => new TestCompanyInvoiceChoiceDto(x.Id, x.Code)).ToListAsync(ct);
        var periods = await db.FiscalPeriods.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && !x.IsClosed && !x.IsReportingLocked).OrderBy(x => x.StartUtc).Select(x => new TestCompanyInvoiceChoiceDto(x.Id, x.Name)).ToListAsync(ct);
        var vouchers = await db.VoucherSeries.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && x.IsActive).Select(x => x.Code).ToListAsync(ct);
        var recipients = await db.Set<TestCompanyApprovedRecipient>().IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId).Select(x => x.Address).ToListAsync(ct);
        var config = await db.AccountingConfigurations.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId, ct);
        var rules = config is not null && packs.TryResolve(config.PolicyPackKey, config.PolicyPackVersion, out var pack) && pack is not null ? pack.Definition.TaxRules.Select(x => x.Key).ToArray() : [];
        return new(company.Currency ?? "", customers, senders, series, periods, vouchers, rules, recipients);
    }
    public async Task<TestCompanyCustomerInvoiceRunDto> GenerateAsync(Guid companyId, GenerateTestCompanyCustomerInvoicesRequest request, CancellationToken ct)
    {
        var executionActor = await OwnerAsync(companyId, ct);
        return await execution.ExecuteAsync(new(companyId, TestCompanyExecutionContext.Current?.CompanyId == companyId ? TestCompanyExecutionContext.Current.Generation : 0, executionActor, "customer-command:" + request.IdempotencyKey), "generation", ct => GenerateAsyncCoreAsync(companyId, request, ct), ct);
    }

    private async Task<TestCompanyCustomerInvoiceRunDto> GenerateAsyncCoreAsync(Guid companyId, GenerateTestCompanyCustomerInvoicesRequest request, CancellationToken ct)
    {
        var actor = await OwnerAsync(companyId, ct); var p = Normalize(request);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(p, Json)))).ToLowerInvariant();
        var id = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () => {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await SqlLockAsync(companyId, "Transaction", ct); await RequireOwnerAsync(companyId, actor, ct);
            var existing = await Runs(companyId).SingleOrDefaultAsync(x => x.IdempotencyKey == p.IdempotencyKey, ct);
            if (existing is not null) {
                if (existing.RequestFingerprint != fingerprint) throw Invalid("Recover the original request; this key was used with different invoice parameters.", "test_company_invoice_conflict");
                await tx.CommitAsync(ct); return existing.Id;
            }
            if (await db.TestCompanyRuns.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.IdempotencyKey == p.IdempotencyKey, ct)) throw Invalid("This key belongs to another test operation.", "test_company_invoice_conflict");
            if (!await db.FinanceCounterparties.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.Id == p.CustomerId && x.CounterpartyType == "customer", ct)) throw Invalid("Select a customer in this company.");
            if (p.StopAt == "delivery") await MappingAsync(companyId, p, ct);
            var currency = (await db.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == companyId, ct)).Currency ?? throw Invalid("Set the company currency first.");
            var r = new TestCompanyRun(Guid.NewGuid(), companyId, Kind, "customer-invoice/1", p.IdempotencyKey, fingerprint, JsonSerializer.Serialize(p, Json), actor, false, currency);
            for (var i = 0; i < p.Count; i++) r.Steps.Add(new(companyId, r.Id, $"invoice_{i + 1:00}", i));
            r.BindGeneration(TestCompanyExecutionContext.Current?.CompanyId == r.CompanyId ? TestCompanyExecutionContext.Current.Generation : 0); db.TestCompanyRuns.Add(r); Queue(r, "start"); await AuditAsync(r, "company.test_customer_invoices_requested", "Customer invoice generation queued through the ordinary Finance lifecycle.", ct);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return r.Id;
        });
        return Map((await LoadAsync(companyId, id, ct))!);
    }
    public async Task<IReadOnlyList<TestCompanyCustomerInvoiceRunDto>> ListAsync(Guid companyId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        var runs = await Runs(companyId).AsNoTracking().Include(x => x.Steps).ThenInclude(x => x.Records).OrderByDescending(x => x.CreatedUtc).Take(50).ToListAsync(ct);
        var correlations = runs.Select(x => x.CorrelationId).ToArray();
        var exhausted = await db.CompanyOutboxMessages.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && x.Status == CompanyOutboxMessageStatus.Failed && correlations.Contains(x.CorrelationId!)).Select(x => x.CorrelationId).Distinct().ToListAsync(ct);
        return runs.Select(r => {
            var dto = Map(r);
            if (r.Status is "completed" or "failed" || !exhausted.Contains(r.CorrelationId)) return dto;
            return dto with { Status = "waiting", Steps = dto.Steps.Select(s => s.Status == "completed" ? s : s with { Status = "waiting", WaitingCondition = "operator_review", Explanation = "A durable instruction for this run exhausted its dispatch attempts. Inspect worker, accounting, PDF storage and email permission diagnostics. Resume the original run after repair; a reserved or uncertain email submission is never resent automatically. " + s.Explanation }).ToArray() };
        }).ToArray();
    }
    public async Task<TestCompanyCustomerInvoiceRunDto> ResumeAsync(Guid companyId, Guid runId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct); var r = await LoadAsync(companyId, runId, ct) ?? throw Invalid("Invoice run was not found in this company.");
        if (r.Status is not ("completed" or "failed")) { Queue(r, "resume:" + clock.GetUtcNow().ToUnixTimeSeconds() / 5); await db.SaveChangesAsync(ct); }
        return Map(r);
    }
    public async Task<(Stream Content, string FileName)> DownloadAsync(Guid companyId, Guid runId, string stepKey, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct); var r = await LoadAsync(companyId, runId, ct) ?? throw Invalid("Invoice run was not found.");
        var id = r.Steps.SingleOrDefault(x => x.Key == stepKey)?.Records.SingleOrDefault(x => x.RecordType == "invoice_artifact")?.RecordId ?? throw Invalid("This run has no issued PDF yet.");
        return await delivery.OpenArtifactAsync(companyId, id, ct);
    }
    public async Task ProcessAsync(TestCompanyCustomerInvoiceRequestedMessage m, CancellationToken ct)
    {
        await execution.ExecuteAsync(new(m.CompanyId, m.ExecutionGeneration, Guid.Empty, "customer:" + m.RunId), "generation", ct => ProcessAsyncCoreAsync(m, ct), ct);
    }

    private async Task ProcessAsyncCoreAsync(TestCompanyCustomerInvoiceRequestedMessage m, CancellationToken ct)
    {
        await using var lease = await locks.TryAcquireAsync($"test-customer-invoices:{m.CompanyId:N}:{m.RunId:N}", TimeSpan.FromMinutes(5), ct);
        if (lease is null) throw new InvalidOperationException("The invoice run is already being processed; retry its durable instruction.");
        // Session SQL lock survives individual owning-command transactions and is released on host death.
        if (db.Database.IsSqlServer()) { await db.Database.OpenConnectionAsync(ct); await SqlLockAsync(m.CompanyId, "Session", ct); }
        try {
            var r = await LoadAsync(m.CompanyId, m.RunId, ct) ?? throw Invalid("Invoice run was not found.");
            if (r.Status is "completed" or "failed") return;
            var p = Parameters(r);
            foreach (var key in r.Steps.OrderBy(x => x.Order).Select(x => x.Key).ToArray()) {
                db.ChangeTracker.Clear(); r = (await LoadAsync(m.CompanyId, m.RunId, ct))!; var s = r.Steps.Single(x => x.Key == key);
                if (s.Status == "completed") continue;
                try {
                    if (r.ExecutionGeneration != m.ExecutionGeneration) throw new TestCompanyException("test_company_stale_generation", "The persisted run belongs to another generation.");
                    await RequireOwnerAsync(m.CompanyId, r.ActorUserId, ct);
                    var draftId = Record(s, "customer_invoice_draft");
                    CustomerInvoiceDraftDto d;
                    if (draftId is null) {
                        var input = new CustomerInvoiceDraftInput(p.CustomerId, CustomerInvoiceDraftDocumentTypes.Invoice, p.IssueDate, p.IssueDate, p.DueDate, r.Currency,
                            CustomerBillingPaymentTermKinds.FixedDays, p.DueDate.DayNumber - p.IssueDate.DayNumber, null, null, "Fictional test invoice; do not pay.", "email", CustomerInvoiceDraftSourceKinds.User, $"test:{r.Id:N}:{key}:seed:{p.Seed}",
                            [new(1, p.Description, p.Quantity, "unit", p.UnitPrice, 0, p.TaxRuleKey, p.TaxClassification, (p.TaxEvidence ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(x => new CustomerInvoiceDraftTaxEvidenceInput(x, $"test:{r.Id:N}:{key}")).ToArray(), RevenueAccountRoleKey: "revenue")], []);
                        d = await drafts.CreateAsync(new(m.CompanyId, input, Action(r, key, "create"), r.ActorUserId, r.CorrelationId), ct);
                        s = await CheckpointAsync(m, key, "customer_invoice_draft", d.Id, ct);
                    } else d = await drafts.GetAsync(new(m.CompanyId, draftId.Value), ct);
                    if (p.StopAt == "drafts") { if (d.Blockers.Count > 0) s.Wait("draft_validation", Explain(d.Blockers)); else s.Complete(); await db.SaveChangesAsync(ct); continue; }
                    await MappingAsync(m.CompanyId, p, ct);
                    if (d.CustomerId != p.CustomerId || d.DeliveryIntent != "email") throw Invalid("The draft customer or delivery intent changed. Inspect the ordinary draft; this run will not deliver it.");
                    var invoiceId = Record(s, "finance_invoice");
                    if (invoiceId is null) {
                        if (d.Status == "issued") {
                            var issuedDraft = await db.CustomerInvoiceDrafts.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == m.CompanyId && x.Id == d.Id, ct);
                            if (issuedDraft.IssuedInvoiceId is null) throw Invalid("Issued invoice identity is unavailable.");
                            s = await CheckpointAsync(m, key, "finance_invoice", issuedDraft.IssuedInvoiceId.Value, ct); invoiceId = issuedDraft.IssuedInvoiceId;
                            if (issuedDraft.IssuedStatutoryDocumentId is Guid documentId) Add(s, "issued_document", documentId);
                            if (issuedDraft.IssuedLedgerEntryId is Guid ledgerId) Add(s, "ledger_entry", ledgerId);
                            await db.SaveChangesAsync(ct);
                        } else {
                            var ready = await drafts.GetReadinessAsync(new(m.CompanyId, d.Id, d.Version), ct);
                            if (!ready.IsAllowed) {
                                if (ready.Blockers.All(x => x.ReasonCode == CustomerInvoiceDraftReasonCodes.ApprovalRequired) && d.Approval is null) {
                                    var submitted = await drafts.SubmitAsync(new(m.CompanyId, d.Id, d.Version, Action(r, key, $"approve:{d.Version}:{d.ResultHash}"), r.ActorUserId, r.CorrelationId), ct);
                                    s = await CheckpointAsync(m, key, "approval_request", submitted.ApprovalRequestId, ct);
                                    s.Wait("approval", "Open the ordinary approval screen and review the current invoice version. Resume this run after the decision.");
                                } else { if (d.Approval is not null) s = await CheckpointAsync(m, key, "approval_request", d.Approval.Id, ct); s.Wait("invoice_readiness", Explain(ready.Blockers)); }
                                await db.SaveChangesAsync(ct); continue;
                            }
                            var issued = await drafts.IssueAsync(new(m.CompanyId, d.Id, d.Version, d.ResultHash, p.SeriesId!.Value, p.FiscalPeriodId!.Value, p.IssueDate, p.VoucherSeriesCode!, Action(r, key, $"issue:{d.Version}:{d.ResultHash}"), r.ActorUserId, r.CorrelationId), ct);
                            s = await CheckpointAsync(m, key, "finance_invoice", issued.InvoiceId, ct); invoiceId = issued.InvoiceId;
                            Add(s, "issued_document", issued.IssuedDocumentId); Add(s, "ledger_entry", issued.LedgerEntryId); await db.SaveChangesAsync(ct);
                        }
                    }
                    var artifact = await delivery.RequestRenderAsync(new(m.CompanyId, invoiceId.Value, "en-US", "native-invoice-pdf-2026.1", r.ActorUserId, r.CorrelationId), ct);
                    s = await CheckpointAsync(m, key, "invoice_artifact", artifact.Id, ct);
                    if (artifact.Status != CustomerInvoiceRenderStatuses.Rendered) { s.Wait("invoice_render", artifact.FailureSummary ?? "The ordinary PDF worker is rendering the issued snapshot. Resume after it completes."); await db.SaveChangesAsync(ct); continue; }
                    var email = await delivery.RequestEmailAsync(new(m.CompanyId, invoiceId.Value, artifact.Id, p.RecipientEmail, "Controlled test company customer invoice", Action(r, key, "email"), r.ActorUserId, r.CorrelationId, p.SenderConnectionId), ct);
                    s = await CheckpointAsync(m, key, "invoice_delivery", email.Id, ct);
                    if (email.Status is CustomerInvoiceDeliveryStatuses.Accepted or CustomerInvoiceDeliveryStatuses.Delivered) { s.Submitted(email.ProviderReference); s.Complete(); }
                    else s.Wait(email.Status == CustomerInvoiceDeliveryStatuses.ReconciliationRequired ? "submission_reconciliation" : "invoice_delivery", email.FailureSummary ?? "Email is queued. Provider acceptance is separate from recipient receipt; receipt has not been verified.");
                    await db.SaveChangesAsync(ct);
                } catch (UnauthorizedAccessException) { s = await ReloadStepAsync(m, key, ct); s.Fail("test_company_invoice_owner_removed", "The initiating owner lost access. This run cannot continue.", true); await db.SaveChangesAsync(ct); }
                catch (CustomerInvoiceDraftException ex) { s = await ReloadStepAsync(m, key, ct); s.Wait("invoice_readiness", ex.ReasonCode + ": " + ex.Message); await db.SaveChangesAsync(ct); }
                catch (CustomerInvoiceDeliveryException ex) { s = await ReloadStepAsync(m, key, ct); s.Wait("invoice_delivery", ex.ReasonCode + ": " + ex.Message); await db.SaveChangesAsync(ct); }
                catch (TestCompanyException ex) { s = await ReloadStepAsync(m, key, ct); s.Wait("invoice_policy", ex.Code + ": " + ex.Message); await db.SaveChangesAsync(ct); }
            }
            db.ChangeTracker.Clear(); r = (await LoadAsync(m.CompanyId, m.RunId, ct))!;
            r.SetStatus(r.Steps.All(x => x.Status == "completed") ? "completed" : r.Steps.Any(x => x.Status == "failed") ? "failed" : "waiting");
            await AuditAsync(r, "company.test_customer_invoices_observed", "Invoice run progress retained. A completed delivery run establishes provider acceptance only; recipient receipt requires separate evidence.", ct); await db.SaveChangesAsync(ct);
            // Bounded automatic observation; a manual resume remains available after setup or approvals.
            if (r.Status == "waiting" && clock.GetUtcNow().UtcDateTime - r.CreatedUtc < TimeSpan.FromMinutes(30)) { Queue(r, "observe:" + clock.GetUtcNow().ToUnixTimeSeconds() / 30, clock.GetUtcNow().UtcDateTime.AddSeconds(30)); await db.SaveChangesAsync(ct); }
        } finally {
            if (db.Database.IsSqlServer()) { await db.Database.ExecuteSqlInterpolatedAsync($"EXEC sys.sp_releaseapplock @Resource={"test-customer-company:" + m.CompanyId.ToString("D")}, @LockOwner='Session';", CancellationToken.None); await db.Database.CloseConnectionAsync(); }
        }
    }
    private async Task MappingAsync(Guid companyId, GenerateTestCompanyCustomerInvoicesRequest p, CancellationToken ct)
    {
        var policy = await db.TestCompanyActionPolicies.IgnoreQueryFilters().AsNoTracking().Include(x => x.Recipients).Include(x => x.Connections).SingleOrDefaultAsync(x => x.CompanyId == companyId, ct);
        if (policy is null || !policy.EmailSendingAllowed || !policy.Recipients.Any(x => x.Address == p.RecipientEmail) || !policy.Connections.Any(x => x.ConnectionId == p.SenderConnectionId)) throw Invalid("Approve this destination and Finance sender in test email permissions before delivery.");
        if (!await db.MailboxConnections.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.Id == p.SenderConnectionId && x.Purpose == MailboxPurpose.Finance && x.Provider == MailboxProvider.StandardEmail && x.Status == MailboxConnectionStatus.Active && x.CapabilityFlags.HasFlag(MailboxCapability.SendMessages), ct)) throw Invalid("Select an active Standard Email Finance sender in this company.");
        if (!await db.StatutoryDocumentSeries.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.Id == p.SeriesId, ct) || !await db.FiscalPeriods.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.Id == p.FiscalPeriodId, ct)) throw Invalid("Select this company's document series and accounting period.");
    }
    private async Task<TestCompanyRunStep> CheckpointAsync(TestCompanyCustomerInvoiceRequestedMessage m, string key, string type, Guid id, CancellationToken ct)
    { db.ChangeTracker.Clear(); var r = (await LoadAsync(m.CompanyId, m.RunId, ct))!; var s = r.Steps.Single(x => x.Key == key); Add(s, type, id); await db.SaveChangesAsync(ct); return s; }
    private async Task<TestCompanyRunStep> ReloadStepAsync(TestCompanyCustomerInvoiceRequestedMessage m, string key, CancellationToken ct) {
        db.ChangeTracker.Clear(); return (await LoadAsync(m.CompanyId, m.RunId, ct))!.Steps.Single(x => x.Key == key);
    }
    private static void Add(TestCompanyRunStep s, string type, Guid id) { if (!s.Records.Any(x => x.RecordType == type && x.RecordId == id)) s.Records.Add(new(s.CompanyId, s.RunId, s.Key, type, id, "customer_invoice_scenario")); }
    private static Guid? Record(TestCompanyRunStep s, string type) => s.Records.SingleOrDefault(x => x.RecordType == type)?.RecordId;
    private IQueryable<TestCompanyRun> Runs(Guid companyId) => db.TestCompanyRuns.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && x.Kind == Kind);
    private Task<TestCompanyRun?> LoadAsync(Guid companyId, Guid id, CancellationToken ct) => Runs(companyId).Include(x => x.Steps).ThenInclude(x => x.Records).SingleOrDefaultAsync(x => x.Id == id, ct);
    private async Task<Guid> OwnerAsync(Guid companyId, CancellationToken ct) { var user = await users.GetCurrentUserAsync(ct) ?? throw new UnauthorizedAccessException(); await RequireOwnerAsync(companyId, user.Id, ct); return user.Id; }
    private async Task RequireOwnerAsync(Guid companyId, Guid actor, CancellationToken ct) {
        if (!await db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.UserId == actor && x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct)) throw new UnauthorizedAccessException();
        if (!await db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.IsTestCompany && !x.IsDemoTenant, ct)) throw Invalid("A persistent test company is required.");
    }
    private Task SqlLockAsync(Guid companyId, string owner, CancellationToken ct) => !db.Database.IsSqlServer() ? Task.CompletedTask : db.Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource={"test-customer-company:" + companyId.ToString("D")}, @LockMode='Exclusive', @LockOwner={owner}, @LockTimeout=15000; IF @r < 0 THROW 51000, 'Customer invoice run is busy.', 1;", ct);
    private void Queue(TestCompanyRun r, string key, DateTime? at = null) => outbox.Enqueue(r.CompanyId, Topic, new TestCompanyCustomerInvoiceRequestedMessage(r.CompanyId, r.Id) { ExecutionGeneration = r.ExecutionGeneration }, r.CorrelationId, at, $"customer-invoices:{r.Id:N}:{key}");
    private Task AuditAsync(TestCompanyRun r, string action, string explanation, CancellationToken ct) => audit.WriteAsync(new(r.CompanyId, AuditActorTypes.User, r.ActorUserId, action, "company", r.CompanyId.ToString(), r.Status == "failed" ? AuditEventOutcomes.Failed : AuditEventOutcomes.Succeeded, explanation, ["customer_invoice_scenario"], new Dictionary<string, string?> { ["runId"] = r.Id.ToString(), ["status"] = r.Status }, r.CorrelationId), ct);
    private static string Action(TestCompanyRun r, string key, string action) => $"test-invoice:{r.Id:N}:{key}:{action}";
    private static string Explain(IReadOnlyList<CustomerInvoiceDraftIssue> issues) { var text = string.Join("\n", issues.Select(x => x.ReasonCode + ": " + x.Explanation)); return text.Length > 1000 ? text[..997] + "..." : text; }
    private static GenerateTestCompanyCustomerInvoicesRequest Parameters(TestCompanyRun r) => JsonSerializer.Deserialize<GenerateTestCompanyCustomerInvoicesRequest>(r.ParametersJson, Json)!;
    private static TestCompanyCustomerInvoiceRunDto Map(TestCompanyRun r) => new(r.Id, r.CompanyId, Parameters(r), r.Status, r.CreatedUtc, r.Steps.OrderBy(x => x.Order).Select(x => new TestCompanyCustomerInvoiceStepDto(x.Key, x.Status, x.WaitingCondition, x.FailureMessage, x.Records.Select(y => new TestCompanyRunRecordDto(y.RecordType, y.RecordId, y.Purpose)).ToArray(), x.ProviderReference)).ToArray());
    private static GenerateTestCompanyCustomerInvoicesRequest Normalize(GenerateTestCompanyCustomerInvoicesRequest p) {
        if (p.TaxEvidence is { Length: > 512 } || (p.TaxEvidence ?? "").Split(',').Length > 8) throw Invalid("Use at most eight explicit tax evidence classifications.");
        if (string.IsNullOrWhiteSpace(p.IdempotencyKey) || p.IdempotencyKey.Trim().Length > 100 || p.CustomerId == Guid.Empty || p.Count is < 1 or > 5 || p.Quantity is <= 0 or > 1000 || p.UnitPrice is < 0 or > 100000 || string.IsNullOrWhiteSpace(p.Description) || p.Description.Length > 120 || string.IsNullOrWhiteSpace(p.TaxRuleKey) || p.TaxRuleKey.Length > 64 || string.IsNullOrWhiteSpace(p.TaxClassification) || p.TaxClassification.Length > 64 || p.IssueDate.Year is < 2000 or > 2100 || p.DueDate < p.IssueDate || p.DueDate > p.IssueDate.AddDays(90) || p.StopAt is not ("drafts" or "delivery")) throw Invalid("Use 1–5 invoices, bounded line values and dates, a customer, tax rule and stopping point.");
        if (p.StopAt == "delivery" && (p.SenderConnectionId is null || p.SeriesId is null || p.FiscalPeriodId is null || string.IsNullOrWhiteSpace(p.VoucherSeriesCode) || p.VoucherSeriesCode.Length > 32 || string.IsNullOrWhiteSpace(p.RecipientEmail) || p.RecipientEmail.Length > 320 || !System.Net.Mail.MailAddress.TryCreate(p.RecipientEmail.Trim(), out var address) || address.Address != p.RecipientEmail.Trim())) throw Invalid("Delivery requires an approved destination, sender, numbering series, period and voucher series.");
        return p with { IdempotencyKey = p.IdempotencyKey.Trim().ToLowerInvariant(), Description = p.Description.Trim(), TaxRuleKey = p.TaxRuleKey.Trim(), TaxClassification = p.TaxClassification.Trim(), RecipientEmail = p.StopAt == "delivery" ? p.RecipientEmail!.Trim().ToLowerInvariant() : null, SenderConnectionId = p.StopAt == "delivery" ? p.SenderConnectionId : null, SeriesId = p.StopAt == "delivery" ? p.SeriesId : null, FiscalPeriodId = p.StopAt == "delivery" ? p.FiscalPeriodId : null, VoucherSeriesCode = p.StopAt == "delivery" ? p.VoucherSeriesCode!.Trim().ToUpperInvariant() : null };
    }
    private static TestCompanyException Invalid(string message, string code = "test_company_invoice_invalid") => new(code, message);
}

public sealed class TestCompanyCustomerInvoiceDispatcher(IServiceScopeFactory scopes) : ITestCompanyCustomerInvoiceDispatcher
{
    public async Task ProcessAsync(TestCompanyCustomerInvoiceRequestedMessage message, CancellationToken ct) {
        using var scope = scopes.CreateScope(); using var tenant = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(message.CompanyId);
        await scope.ServiceProvider.GetRequiredService<TestCompanyCustomerInvoiceService>().ProcessAsync(message, ct);
    }
}
