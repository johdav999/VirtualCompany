using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Workflows;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class TestCompanySupplierBillService(VirtualCompanyDbContext db, ICurrentUserCompanyService users,
    IServiceScopeFactory scopes, ITestCompanySupplierInvoiceRenderer renderer, ICompanyDocumentStorage storage,
    ICompanyOutboxEnqueuer outbox, IAuditEventWriter audit, TimeProvider clock, IDistributedLockProvider locks, ITestCompanyExecutionBoundary execution) : ITestCompanySupplierBillService
{
    public const string Kind = "supplier_bill";
    private const string Version = "supplier-invoice/1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public async Task<TestCompanySupplierBillSetupDto> SetupAsync(Guid companyId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        var connections = await db.MailboxConnections.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId &&
            x.Status == MailboxConnectionStatus.Active).ToListAsync(ct);
        return new(connections.Select(x => new TestCompanySupplierMailboxDto(x.Id, x.EmailAddress, x.Purpose.ToStorageValue(),
            x.Provider == MailboxProvider.StandardEmail && x.Purpose != MailboxPurpose.Finance && x.CapabilityFlags.HasFlag(MailboxCapability.SendMessages),
            x.Purpose == MailboxPurpose.Finance && x.CapabilityFlags.HasFlag(MailboxCapability.ReadMessages))).ToArray(),
            "Connect a separate controlled supplier through Standard Email (Sales purpose), and an isolated Finance receiving mailbox. Approve the supplier connection and receiving address in test email permissions. Extraction and normal human bill review remain required.",
            (await db.Companies.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == companyId, ct)).Currency ?? "");
    }
    public async Task<TestCompanySupplierBillRunDto> SendAsync(Guid companyId, SendTestCompanySupplierBillsRequest request, CancellationToken ct)
    {
        var executionActor = await OwnerAsync(companyId, ct);
        return await execution.ExecuteAsync(new(companyId, TestCompanyExecutionContext.Current?.CompanyId == companyId ? TestCompanyExecutionContext.Current.Generation : 0, executionActor, "supplier-command:" + request.IdempotencyKey), "generation", ct => SendAsyncCoreAsync(companyId, request, ct), ct);
    }

    private async Task<TestCompanySupplierBillRunDto> SendAsyncCoreAsync(Guid companyId, SendTestCompanySupplierBillsRequest request, CancellationToken ct, RunTestCompanySupplierScenarioRequest? scenario = null)
    {
        var actor = await OwnerAsync(companyId, ct); var p = Normalize(request);
        var fingerprint = TestCompanyPopulationTemplateV1.Hash(SerializeParameters(p, scenario));
        var id = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear(); await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await LockAsync(companyId, ct); await RequireOwnerAsync(companyId, actor, ct);
            var existing = await db.TestCompanyRuns.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.ExecutionGeneration == (TestCompanyExecutionContext.Current == null ? 0 : TestCompanyExecutionContext.Current.Generation) && x.IdempotencyKey == p.IdempotencyKey, ct);
            if (existing is not null)
            {
                if (existing.Kind != Kind || existing.RequestFingerprint != fingerprint) throw Invalid("This request key already describes another operation. Recover the original request.", "test_company_supplier_conflict");
                return existing.Id;
            }
            var company = await db.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == companyId, ct);
            if (!string.Equals(company.Currency, p.Currency, StringComparison.OrdinalIgnoreCase)) throw Invalid("Use the populated company's currency for this scenario.");
            var sender = await db.MailboxConnections.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == p.SenderConnectionId, ct);
            var receiver = await db.MailboxConnections.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == p.ReceivingConnectionId, ct);
            if (sender is null || receiver is null) throw Invalid("Both mailbox connections must belong to the selected company.");
            p = p with { SenderAddress = sender.EmailAddress, ReceivingAddress = receiver.EmailAddress, BuyerName = company.Name };
            await GatewayAsync(companyId, g => g.ValidateAsync(companyId, actor, p, ct));
            var storedParameters = JsonNode.Parse(SerializeParameters(p, scenario))!.AsObject();
            if (scenario?.OriginalBillId is Guid originalId)
                storedParameters["originalInvoiceNumber"] = await db.FinanceBills.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && x.Id == originalId).Select(x => x.BillNumber).SingleAsync(ct);
            var run = new TestCompanyRun(Guid.NewGuid(), companyId, Kind, scenario is null ? Version : $"supplier-{scenario.Scenario}/1", p.IdempotencyKey, fingerprint,
                storedParameters.ToJsonString(Json), actor, false, p.Currency);
            for (var i = 0; i < (scenario?.Scenario == "duplicate" ? 2 : p.Count); i++) run.Steps.Add(new(companyId, run.Id, $"bill_{i + 1:00}", i));
            run.Steps.Add(new(companyId, run.Id, "observation", scenario?.Scenario == "duplicate" ? 2 : p.Count));
            run.BindGeneration(TestCompanyExecutionContext.Current?.CompanyId == run.CompanyId ? TestCompanyExecutionContext.Current.Generation : 0); db.TestCompanyRuns.Add(run); Queue(run, "send");
            await AuditAsync(run, "company.test_supplier_bills_requested", "Queued controlled supplier PDF inputs; receipt and ordinary review are required.", ct);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return run.Id;
        });
        return (await GetAsync(companyId, id, ct))!;
    }
    public async Task<IReadOnlyList<TestCompanySupplierBillRunDto>> ListAsync(Guid companyId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        var runs = await Runs(companyId).AsNoTracking().Include(x => x.Steps).ThenInclude(x => x.Records).OrderByDescending(x => x.CreatedUtc).Take(50).ToListAsync(ct);
        var results = new List<TestCompanySupplierBillRunDto>(); foreach (var run in runs) results.Add(await MapAsync(run, ct)); return results;
    }
    public async Task<TestCompanySupplierBillRunDto?> GetAsync(Guid companyId, Guid runId, CancellationToken ct)
    { await OwnerAsync(companyId, ct); var run = await LoadAsync(companyId, runId, ct); return run is null ? null : await MapAsync(run, ct); }
    public async Task<TestCompanySupplierBillRunDto> ObserveAsync(Guid companyId, Guid runId, CancellationToken ct)
    {
        var executionActor = await OwnerAsync(companyId, ct);
        var retained = await Runs(companyId).AsNoTracking().SingleOrDefaultAsync(x => x.Id == runId, ct) ?? throw Invalid("Supplier run was not found in this company.");
        return await execution.ExecuteAsync(new(companyId, retained.ExecutionGeneration, executionActor, "supplier-observe:" + runId), "inbox", ct => ObserveAsyncCoreAsync(companyId, runId, ct), ct);
    }

    private async Task<TestCompanySupplierBillRunDto> ObserveAsyncCoreAsync(Guid companyId, Guid runId, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        var run = await LoadAsync(companyId, runId, ct) ?? throw Invalid("Supplier run was not found in this company.");
        // A command queues observation; queries never scan or mutate. Recovery cannot submit an existing attempt again.
        Queue(run, "manual-observe:" + clock.GetUtcNow().ToUnixTimeSeconds() / 30);
        await db.SaveChangesAsync(ct);
        return (await GetAsync(companyId, runId, ct))!;
    }
    public async Task<(Stream Content, string FileName)> DownloadAsync(Guid companyId, Guid runId, string stepKey, CancellationToken ct)
    {
        await OwnerAsync(companyId, ct);
        var run = await LoadAsync(companyId, runId, ct) ?? throw Invalid("Supplier run was not found in this company.");
        var step = run.Steps.SingleOrDefault(x => x.Key == stepKey && x.Records.Any(y => y.RecordType == "company_knowledge_document"))
            ?? throw Invalid("The retained scenario PDF is not available.");
        var document = await DocumentAsync(companyId, step, ct);
        return (await storage.OpenReadAsync(document.StorageKey, ct), document.OriginalFileName!);
    }
    internal async Task ExecuteAsync(TestCompanySupplierBillRequestedMessage m, CancellationToken ct)
    {
        await execution.ExecuteAsync(new(m.CompanyId, m.ExecutionGeneration, Guid.Empty, "supplier:" + m.RunId), "generation", ct => ExecuteAsyncCoreAsync(m, ct), ct);
    }

    private async Task ExecuteAsyncCoreAsync(TestCompanySupplierBillRequestedMessage m, CancellationToken ct)
    {
        await using var lease = await locks.TryAcquireAsync($"test-supplier-run:{m.CompanyId:N}:{m.RunId:N}", TimeSpan.FromMinutes(5), ct);
        if (lease is null) return;
        var initial = await LoadAsync(m.CompanyId, m.RunId, ct) ?? throw Invalid("Supplier run was not found in this company.");
        if (initial.ExecutionGeneration != m.ExecutionGeneration) throw new TestCompanyException("test_company_stale_generation", "The persisted run belongs to another generation.");
        if (initial.Status == "completed") return;
        try { await RequireOwnerAsync(m.CompanyId, initial.ActorUserId, ct); }
        catch (UnauthorizedAccessException)
        {
            foreach (var step in initial.Steps.Where(x => x.Status != "completed")) step.Fail("supplier_owner_removed", "The initiating owner is no longer authorised. Preserve this run for inspection; no supplier message is resent.", true);
            initial.SetStatus("failed");
            await AuditAsync(initial, "company.test_supplier_owner_removed", "Supplier execution stopped because its initiating owner lost authority.", ct, AuditEventOutcomes.Failed);
            await db.SaveChangesAsync(ct); return;
        }
        var p = Parameters(initial);
        foreach (var key in initial.Steps.Where(x => x.Key != "observation").OrderBy(x => x.Order).Select(x => x.Key))
        {
            // Persist the attempt before entering the provider. SQL locking + the attempts concurrency token protect duplicate delivery.
            var send = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear(); await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await LockAsync(m.CompanyId, ct); var run = (await LoadAsync(m.CompanyId, m.RunId, ct))!;
                await RequireOwnerAsync(m.CompanyId, run.ActorUserId, ct); var step = run.Steps.Single(x => x.Key == key);
                if (step.ExternalMessageId is not null || step.Status is "failed" or "completed") return false;
                try { await GatewayAsync(m.CompanyId, g => g.ValidateAsync(m.CompanyId, run.ActorUserId, p, ct)); }
                catch (Exception ex) when (ex is TestCompanyException or MailboxProviderExecutionException or UnauthorizedAccessException or InvalidOperationException)
                {
                    step.Fail("supplier_dispatch_blocked", Safe(ex), true); run.SetStatus("failed");
                    await AuditAsync(run, "company.test_supplier_dispatch_blocked", "Supplier dispatch stopped by current permissions or connection readiness.", ct, AuditEventOutcomes.Failed);
                    await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return false;
                }
                var invoice = Invoice(run, step.Order); var bytes = renderer.Render(invoice);
                var documentId = TestCompanyPopulationTemplateV1.Id(run.CompanyId, $"supplier:{run.Id:N}:{key}");
                var objectKey = $"companies/{run.CompanyId:N}/knowledge/{documentId:N}/{invoice.Number}.pdf";
                await using var stream = new MemoryStream(bytes, false);
                var stored = await storage.WriteAsync(new(run.CompanyId, documentId, objectKey, invoice.Number + ".pdf", "application/pdf", stream), ct);
                var access = new CompanyKnowledgeDocumentAccessScope(run.CompanyId, CompanyKnowledgeDocumentAccessScope.CompanyVisibility,
                    new Dictionary<string, JsonNode?> { ["data_scopes"] = new JsonArray("finance", "operations") });
                db.CompanyKnowledgeDocuments.Add(new CompanyKnowledgeDocument(documentId, run.CompanyId, "Fictional supplier invoice " + invoice.Number,
                    CompanyKnowledgeDocumentType.Reference, stored.StorageKey, stored.StorageUrl, invoice.Number + ".pdf", "application/pdf", ".pdf", bytes.Length,
                    new Dictionary<string, JsonNode?> { ["purpose"] = "supplier_scenario_input", ["runId"] = run.Id.ToString("D"),
                        ["contentHash"] = Convert.ToHexString(SHA256.HashData(bytes)), ["invoiceNumber"] = invoice.Number,
                        ["net"] = invoice.Net, ["tax"] = invoice.Tax, ["total"] = invoice.Total }, access, run.CorrelationId));
                Add(step, "company_knowledge_document", documentId);
                step.ReserveSubmission($"<vc-supplier-{run.Id:N}-{step.Order}@virtualcompany.invalid>"); run.SetStatus("ambiguous");
                await AuditAsync(run, "company.test_supplier_submission_reserved", "Persisted supplier submission checkpoint before SMTP execution.", ct);
                await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return true;
            });
            if (!send) continue;
            var current = (await LoadAsync(m.CompanyId, m.RunId, ct))!; var s = current.Steps.Single(x => x.Key == key);
            var document = await DocumentAsync(m.CompanyId, s, ct);
            await using var content = await storage.OpenReadAsync(document.StorageKey, ct); using var buffer = new MemoryStream(); await content.CopyToAsync(buffer, ct);
            try
            {
                var result = await GatewayAsync(m.CompanyId, g => g.SubmitAsync(m.CompanyId, current.ActorUserId, p, s.ExternalMessageId!, Invoice(current, s.Order).Number, buffer.ToArray(), ct));
                if (result.Outcome == MailboxSubmissionOutcome.Accepted) s.Submitted(result.ProviderReference);
                else if (result.Outcome == MailboxSubmissionOutcome.Ambiguous)
                    s.Uncertain("The provider did not confirm submission. Reconcile sent mail and receipt; this input will not be resent automatically.");
                else if (result.Outcome != MailboxSubmissionOutcome.Ambiguous)
                    s.Fail(result.SafeFailureCode ?? "supplier_submission_rejected", "The provider rejected submission. Inspect this run; it will not resend automatically.", true);
            }
            catch (Exception ex) when (ex is TestCompanyException or MailboxProviderExecutionException or UnauthorizedAccessException)
            { s.Fail("supplier_dispatch_blocked", Safe(ex), true); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { s.Uncertain("Submission could not be confirmed after an interrupted response. Reconcile this message and receiving PDF; do not resend an unresolved attempt."); }
            await db.SaveChangesAsync(ct);
        }
        await ObservePersistedAsync(m, p, ct);
    }
    private async Task ObservePersistedAsync(TestCompanySupplierBillRequestedMessage m, SendTestCompanySupplierBillsRequest p, CancellationToken ct)
    {
        db.ChangeTracker.Clear(); var run = (await LoadAsync(m.CompanyId, m.RunId, ct))!;
        var observer = run.Steps.Single(x => x.Key == "observation");
        string? scanError = null;
        if (run.Steps.Any(x => x.ExternalMessageId is not null && x.Status != "failed"))
            try { await GatewayAsync(m.CompanyId, g => g.ScanAsync(m.CompanyId, p.ReceivingConnectionId, ct)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { scanError = "Receiving mailbox could not be scanned. Reconnect it and observe again; no supplier message will be resent."; }
        foreach (var step in run.Steps.Where(x => x.Key != "observation" && x.Status is not ("failed" or "completed")))
        {
            if (step.ExternalMessageId is null) continue;
            if (step.Status == "ambiguous")
            {
                try { var reference = await GatewayAsync(m.CompanyId, g => g.FindSentAsync(m.CompanyId, p, step.ExternalMessageId, ct)); if (reference is not null) step.Submitted(reference); }
                catch (Exception ex) when (ex is not OperationCanceledException) { /* Keep unresolved submission visible. */ }
            }
            var invoice = Invoice(run, step.Order);
            var snapshots = await db.EmailMessageSnapshots.IgnoreQueryFilters().AsNoTracking().Include(x => x.Attachments)
                .Where(x => x.CompanyId == m.CompanyId && x.MailboxConnectionId == p.ReceivingConnectionId &&
                    x.Subject == "Supplier invoice " + invoice.Number && x.FromAddress == p.SenderAddress).ToListAsync(ct);
            var document = await DocumentAsync(m.CompanyId, step, ct);
            var hash = document.Metadata["contentHash"]?.ToString() ?? "";
            var verified = false;
            foreach (var snapshot in snapshots)
            foreach (var attachment in snapshot.Attachments.Where(x => x.FileName == invoice.Number + ".pdf"))
            {
                var retained = step.Records.Any(x => x.RecordType == "email_attachment" && x.RecordId == attachment.Id);
                bool matches;
                try { matches = retained || await GatewayAsync(m.CompanyId, g => g.VerifyReceiptAsync(m.CompanyId, p.ReceivingConnectionId,
                    snapshot.ExternalMessageId, attachment.ExternalAttachmentId, step.ExternalMessageId, hash, ct)); }
                catch (Exception ex) when (ex is not OperationCanceledException) { matches = false; }
                if (!matches) continue;
                verified = true;
                Add(step, "email_message", snapshot.Id); Add(step, "email_attachment", attachment.Id);
                var extraction = await db.NormalizedBillExtractions.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.CompanyId == m.CompanyId &&
                    x.SourceEmailId == snapshot.Id.ToString() && x.SourceAttachmentId == attachment.Id.ToString(), ct);
                if (extraction is not null) Add(step, "bill_extraction", extraction.Id);
                var bill = await db.DetectedBills.IgnoreQueryFilters().AsNoTracking().Include(x => x.Fields).SingleOrDefaultAsync(x => x.CompanyId == m.CompanyId &&
                    x.SourceEmailId == snapshot.Id.ToString() && x.SourceAttachmentId == attachment.Id.ToString(), ct);
                if (bill is null) { step.Wait("extraction", "Receipt was verified. Ordinary extraction has not produced a bill; check the inbox extraction diagnostics."); continue; }
                Add(step, "detected_bill", bill.Id);
                if (bill.InvoiceNumber != invoice.Number || bill.TotalAmount != invoice.Total || bill.VatAmount != invoice.Tax || bill.Currency != p.Currency ||
                    bill.InvoiceDateUtc is not DateTime invoiceDate || DateOnly.FromDateTime(invoiceDate) != p.InvoiceDate ||
                    bill.DueDateUtc is not DateTime dueDate || DateOnly.FromDateTime(dueDate) != p.DueDate)
                { step.Fail("supplier_extraction_mismatch", "Ordinary extraction differs from the retained PDF totals, dates or invoice identity. Review the extracted bill; no replacement bill is inserted.", true); continue; }
                var scanCorrelation = MailboxInboxScanCorrelation.ForRun(m.CompanyId, snapshot.EmailIngestionRunId);
                var task = await db.WorkTasks.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == m.CompanyId && x.Type == MailboxInboxScanCorrelation.TaskType &&
                    x.CorrelationId == scanCorrelation).OrderByDescending(x => x.CreatedUtc).FirstOrDefaultAsync(ct);
                if (task is not null) Add(step, "work_task", task.Id);
                var review = await db.FinanceBillReviewStates.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == m.CompanyId && x.DetectedBillId == bill.Id, ct);
                if (review is not null) Add(step, "finance_bill_review", review.Id);
                var actions = await db.FinanceBillReviewActions.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == m.CompanyId && x.DetectedBillId == bill.Id).ToListAsync(ct);
                foreach (var action in actions) Add(step, "finance_bill_review_action", action.Id);
                var operational = await db.FinanceBills.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == m.CompanyId && x.SourceDetectedBillId == bill.Id, ct);
                if (operational is not null) Add(step, "finance_bill", operational.Id);
                if (await ObserveScenarioOutcomeAsync(run, step, bill, operational, review, ct)) continue;
                if (review?.Status == FinanceBillInboxStatuses.Rejected) step.Fail("supplier_review_rejected", "The ordinary bill review was rejected. Preserve its history; this scenario will not resend.", true);
                else if (review?.Status == FinanceBillInboxStatuses.Approved && operational is not null && actions.Any(x => x.Action == "approve")) step.Complete();
                else step.Wait("bill_review", "Open the ordinary bill inbox, resolve validation blockers and approve through its authorised review action. Observe again after the decision.");
                if (operational is not null)
                {
                    var proposals = await db.SupplierInvoicePaymentProposals.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == m.CompanyId && x.BillId == operational.Id).OrderByDescending(x => x.CreatedUtc).ToListAsync(ct);
                    foreach (var proposal in proposals)
                    {
                        if (proposal.TaskId is Guid taskId) Add(step, "work_task", taskId);
                        if (proposal.ApprovalRequestId is Guid approvalId)
                        {
                            Add(step, "approval_request", approvalId);
                            if (proposal.Id != proposals[0].Id) continue; // Retain historical links; observe the current proposal's decision.
                            var approval = await db.ApprovalRequests.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == m.CompanyId && x.Id == approvalId, ct);
                            if (approval.Status != ApprovalRequestStatus.Approved || proposal.Status != SupplierInvoicePaymentProposalStatuses.ReadyForPayment)
                                step.Wait("approval", "The linked ordinary approval is not ready. Resolve it through the normal approval workflow, then observe again.");
                        }
                    }
                }
            }
            if (!verified && step.Status != "failed")
            {
                if (clock.GetUtcNow().UtcDateTime - run.CreatedUtc > TimeSpan.FromHours(24))
                    step.Wait(step.Status == "ambiguous" ? "submission_reconciliation" : "receipt_timeout", "Receipt has not been verified within 24 hours. Observe after repairing the mailbox; do not resend an unresolved attempt.");
                else if (step.Status != "ambiguous") step.Wait("receipt", scanError);
            }
        }
        // Serialize only the persistence/scheduling phase. Provider calls are never inside a replayable SQL transaction.
        var previousStatus = run.Status;
        var all = run.Steps.Where(x => x.Key != "observation").ToArray();
        if (observer.Status != "failed") observer.Start();
        if (all.All(x => x.Status == "completed")) { observer.Complete(); run.SetStatus("completed"); }
        else if (all.Any(x => x.Status == "failed")) { observer.Fail("supplier_run_requires_review", "One or more supplier inputs stopped. Inspect each retained result; no automatic resend is permitted.", true); run.SetStatus("failed"); }
        else { observer.Wait("ordinary_ingestion"); run.SetStatus(all.Any(x => x.Status == "ambiguous" || x.WaitingCondition == "submission_reconciliation") ? "ambiguous" : "waiting"); }
        if (observer.Status == "waiting" && observer.Attempts < 60 && clock.GetUtcNow().UtcDateTime - run.CreatedUtc < TimeSpan.FromHours(24))
            Queue(run, "observe:" + observer.Attempts, clock.GetUtcNow().UtcDateTime.AddSeconds(30));
        else if (observer.Status == "waiting") observer.Wait("observation_timeout", "Automatic observation paused. Use Observe again after checking the inbox or making a review decision; it never resends an existing attempt.");
        if (run.Status != previousStatus)
            await AuditAsync(run, "company.test_supplier_observation_changed", "Supplier run now reports " + run.Status + " from ordinary persisted receipt and review evidence.", ct,
                run.Status == "failed" ? AuditEventOutcomes.Failed : AuditEventOutcomes.Succeeded);
        await db.SaveChangesAsync(ct);
    }
    private static SendTestCompanySupplierBillsRequest Normalize(SendTestCompanySupplierBillsRequest p)
    {
        if (string.IsNullOrWhiteSpace(p.IdempotencyKey) || p.IdempotencyKey.Length > 128 || p.Count is < 1 or > 5 ||
            string.IsNullOrWhiteSpace(p.SupplierName) || p.SupplierName.Trim().Length > 60 || p.SupplierName.Any(x => x < 32 || x > 126) ||
            p.InvoiceDate.Year is < 2000 or > 2100 || p.DueDate.Year > 2100 || p.DueDate < p.InvoiceDate || p.DueDate.DayNumber - p.InvoiceDate.DayNumber > 90 ||
            p.SenderConnectionId == Guid.Empty || p.ReceivingConnectionId == Guid.Empty || p.Currency is null || p.Currency.Length != 3 || p.Currency.Any(x => !char.IsAsciiLetter(x)))
            throw Invalid("Use 1–5 bills, a fictional supplier name of 1–60 printable Latin characters, ordered invoice/due dates within 90 days, company currency and both mailbox connections.");
        return p with { IdempotencyKey = p.IdempotencyKey.Trim().ToLowerInvariant(), SupplierName = p.SupplierName.Trim(), Currency = p.Currency.ToUpperInvariant(), SenderAddress = null, ReceivingAddress = null, BuyerName = null };
    }
    internal static TestCompanySupplierInvoice Invoice(TestCompanyRun run, int ordinal)
    {
        if (Scenario(run) is { } scenario) return ScenarioInvoice(run, ordinal, scenario);
        var p = Parameters(run); var price = TestCompanyPopulationTemplateV1.Price(p.Seed, "supplier:" + ordinal); var quantity = ordinal + 1m;
        var net = quantity * price; var tax = decimal.Round(net * .25m, 2, MidpointRounding.AwayFromZero);
        return new($"TEST-{run.Id:N}"[..29] + $"-{ordinal + 1:00}", p.SupplierName, p.BuyerName!, p.InvoiceDate, p.DueDate, p.Currency, quantity, price, net, tax, net + tax);
    }
    private async Task<CompanyKnowledgeDocument> DocumentAsync(Guid companyId, TestCompanyRunStep s, CancellationToken ct)
    { var id = s.Records.Single(x => x.RecordType == "company_knowledge_document").RecordId; return await db.CompanyKnowledgeDocuments.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == companyId && x.Id == id, ct); }
    private async Task<Guid> OwnerAsync(Guid companyId, CancellationToken ct)
    { var user = await users.GetCurrentUserAsync(ct) ?? throw new UnauthorizedAccessException(); await RequireOwnerAsync(companyId, user.Id, ct); return user.Id; }
    private async Task RequireOwnerAsync(Guid companyId, Guid actor, CancellationToken ct)
    {
        if (!await db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.UserId == actor && x.Role == CompanyMembershipRole.Owner && x.Status == CompanyMembershipStatus.Active, ct)) throw new UnauthorizedAccessException();
        if (!await db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.IsTestCompany && !x.IsDemoTenant, ct)) throw Invalid("A persistent test company is required.");
    }
    private async Task LockAsync(Guid companyId, CancellationToken ct)
    {
        if (!db.Database.IsSqlServer()) return;
        var resource = $"test-company-supplier:{companyId:D}";
        await db.Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000; IF @r < 0 THROW 51000, 'Supplier run is busy.', 1;", ct);
    }
    private IQueryable<TestCompanyRun> Runs(Guid companyId) => db.TestCompanyRuns.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && x.Kind == Kind);
    private Task<TestCompanyRun?> LoadAsync(Guid companyId, Guid id, CancellationToken ct) => Runs(companyId).Include(x => x.Steps).ThenInclude(x => x.Records).SingleOrDefaultAsync(x => x.Id == id, ct);
    private static SendTestCompanySupplierBillsRequest Parameters(TestCompanyRun r) => JsonSerializer.Deserialize<SendTestCompanySupplierBillsRequest>(r.ParametersJson, Json)!;
    private static void Add(TestCompanyRunStep s, string type, Guid id)
    { if (!s.Records.Any(x => x.RecordType == type && x.RecordId == id)) s.Records.Add(new(s.CompanyId, s.RunId, s.Key, type, id, "supplier_scenario")); }
    private void Queue(TestCompanyRun r, string key, DateTime? at = null) => outbox.Enqueue(r.CompanyId, CompanyOutboxTopics.TestCompanySupplierBillRequested,
        new TestCompanySupplierBillRequestedMessage(r.CompanyId, r.Id) { ExecutionGeneration = r.ExecutionGeneration }, r.CorrelationId, at, $"supplier:{r.Id:N}:{key}");
    private Task AuditAsync(TestCompanyRun r, string action, string reason, CancellationToken ct, string outcome = AuditEventOutcomes.Succeeded) => audit.WriteAsync(new(r.CompanyId, AuditActorTypes.User, r.ActorUserId,
        action, AuditTargetTypes.Company, r.CompanyId.ToString(), outcome, reason, ["supplier_scenario"], new Dictionary<string, string?> { ["runId"] = r.Id.ToString(), ["status"] = r.Status }), ct);
    private async Task GatewayAsync(Guid companyId, Func<ITestCompanySupplierMailboxGateway, Task> action)
    { using var scope = scopes.CreateScope(); using var tenant = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(companyId); await action(scope.ServiceProvider.GetRequiredService<ITestCompanySupplierMailboxGateway>()); }
    private async Task<T> GatewayAsync<T>(Guid companyId, Func<ITestCompanySupplierMailboxGateway, Task<T>> action)
    { using var scope = scopes.CreateScope(); using var tenant = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(companyId); return await action(scope.ServiceProvider.GetRequiredService<ITestCompanySupplierMailboxGateway>()); }
    private static TestCompanyException Invalid(string message, string code = "test_company_supplier_invalid") => new(code, message);
    private static string Safe(Exception ex) => ex is TestCompanyException or MailboxProviderExecutionException ? ex.Message : "Current owner access or mailbox readiness blocks supplier dispatch. Reconnect and inspect its policy.";
    private async Task<TestCompanySupplierBillRunDto> MapAsync(TestCompanyRun r, CancellationToken ct)
    {
        var result = Map(r);
        var prefix = $"supplier:{r.Id:N}:";
        var exhausted = await db.CompanyOutboxMessages.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == r.CompanyId &&
            x.Topic == CompanyOutboxTopics.TestCompanySupplierBillRequested && x.IdempotencyKey != null && x.IdempotencyKey.StartsWith(prefix) &&
            x.Status == CompanyOutboxMessageStatus.Failed, ct);
        if (!exhausted || !result.Steps.Any(x => x.MessageId is null && x.Key != "observation" && x.Status == "queued")) return result;
        return result with { Status = "failed", Steps = result.Steps.Select(x => x.MessageId is null && x.Status == "queued" ? x with {
            Status = "failed", WaitingCondition = "operator_review", FailureMessage = "The durable instruction exhausted preparation or dispatch attempts before a submission checkpoint was recorded. Repair document storage or worker configuration and use Observe again to recover this original run. Existing submission checkpoints are never resent."
        } : x).ToArray() };
    }
    private static TestCompanySupplierBillRunDto Map(TestCompanyRun r) => new(r.Id, r.CompanyId, Parameters(r), r.Status, r.CreatedUtc, r.CompletedUtc,
        r.Steps.OrderBy(x => x.Order).Select(x => new TestCompanySupplierBillStepDto(x.Key, x.Status, x.Attempts, x.ExternalMessageId, x.ProviderReference,
            x.WaitingCondition, x.FailureMessage, x.Records.Select(y => new TestCompanyRunRecordDto(y.RecordType, y.RecordId, y.Purpose)).ToArray())).ToArray());
}
public sealed class TestCompanySupplierBillDispatcher(IServiceScopeFactory scopes) : ITestCompanySupplierBillDispatcher
{
    public async Task ProcessAsync(TestCompanySupplierBillRequestedMessage message, CancellationToken ct)
    { using var scope = scopes.CreateScope(); await scope.ServiceProvider.GetRequiredService<TestCompanySupplierBillService>().ExecuteAsync(message, ct); }
}
