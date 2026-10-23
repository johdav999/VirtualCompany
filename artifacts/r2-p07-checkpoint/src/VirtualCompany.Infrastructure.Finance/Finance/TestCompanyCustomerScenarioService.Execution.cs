using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class TestCompanyCustomerScenarioService
{
    public async Task ProcessAsync(TestCompanyCustomerScenarioRequestedMessage message, CancellationToken ct)
    {
        var initial = await LoadAsync(message.CompanyId, message.RunId, ct);
        if (initial.ExecutionGeneration != message.Generation) throw Error("customer_scenario_generation_mismatch", "The queued generation does not match the retained scenario.");
        await boundary.ExecuteAsync(new(message.CompanyId, message.Generation, initial.ActorUserId, "customer-scenario-worker:" + initial.Id, RunId: initial.Id), "generation", async token =>
        {
            // Serialize all customer scenario settlements in a company. The SQL lock is
            // authoritative across hosts and is released by SQL when the process dies.
            if (db.Database.IsSqlServer())
            {
                await db.Database.OpenConnectionAsync(token);
                await db.Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource={"customer-scenario:" + message.CompanyId.ToString("D")}, @LockMode='Exclusive', @LockOwner='Session', @LockTimeout=15000; IF @r < 0 THROW 51000, 'Customer scenarios are busy.', 1;", token);
            }
            try
            {
                db.ChangeTracker.Clear(); var r = await LoadAsync(message.CompanyId, message.RunId, token);
                if (r.Status is "completed" or "failed") return;
                await RequireOwnerAsync(r.CompanyId, r.ActorUserId, token);
                var p = Parameters(r);
                if (r.DefinitionHash != Definition(p.Scenario).DefinitionHash) throw Error("customer_scenario_definition_changed", "This scenario's immutable version is unavailable.");
                foreach (var key in r.Steps.OrderBy(x => x.Order).Select(x => x.Key).ToArray())
                {
                    db.ChangeTracker.Clear(); r = await LoadAsync(message.CompanyId, message.RunId, token);
                    if (r.Steps.Single(x => x.Key == key).Status == "completed") continue;
                    await boundary.CheckAsync(r.CompanyId, r.ExecutionGeneration, token);
                    try
                    {
                        if (p.Scenario == "customer_overdue") await OverdueAsync(r, key, token);
                        else await ReceiptAsync(r, key, token);
                    }
                    catch (Exception ex) when (ex is FinanceValidationException or AccountingPostingException or CustomerCollectionException or TestCompanyException or UnauthorizedAccessException)
                    {
                        db.ChangeTracker.Clear(); r = await LoadAsync(message.CompanyId, message.RunId, token);
                        var s = r.Steps.Single(x => x.Key == key);
                        if (ex is UnauthorizedAccessException) s.Fail("customer_scenario_owner_removed", "The initiating owner lost authority. Use a current owner and a fresh scenario.", true);
                        else
                        {
                            var reason = ex switch { TestCompanyException t => t.Code, AccountingPostingException a => a.ReasonCode, CustomerCollectionException c => c.ReasonCode, _ => "ordinary_reconciliation_review_required" };
                            var explanation = ex is FinanceValidationException validation ? string.Join(" ", validation.Errors.SelectMany(x => x.Value)) : ex.Message;
                            s.Wait(reason, explanation.Length > 1000 ? explanation[..1000] : explanation);
                        }
                        await db.SaveChangesAsync(token);
                    }
                    // Never post a later receipt through an unresolved earlier receipt.
                    db.ChangeTracker.Clear(); r = await LoadAsync(message.CompanyId, message.RunId, token);
                    if (r.Steps.Single(x => x.Key == key).Status != "completed") break;
                }
                var invoice = await RequireInvoiceAsync(r.CompanyId, p.InvoiceId, token);
                var allCompleted = r.Steps.All(x => x.Status == "completed");
                r.SetStatus(r.Steps.Any(x => x.Status == "failed") ? "failed" : allCompleted ? "completed" : "waiting");
                // A full receipt request with insufficient inputs remains truthful after
                // its real partial postings. A new request can pay the actual remainder.
                if (allCompleted && p.Scenario == "customer_full_receipt" && await RemainingAsync(invoice, token) > 0)
                    r.SetStatus("waiting");
                await AuditAsync(r, "company.test_customer_scenario_observed", "Ordinary reconciliation and collection outcomes were retained; no customer reminder was sent by this scenario.", token);
                if (r.Status == "waiting" && r.Steps.Any(x => x.WaitingCondition == "bank_feed") && clock.GetUtcNow().UtcDateTime - r.CreatedUtc < TimeSpan.FromMinutes(30))
                    Queue(r, "observe:" + clock.GetUtcNow().ToUnixTimeSeconds() / 30, clock.GetUtcNow().UtcDateTime.AddSeconds(30));
                await db.SaveChangesAsync(token);
            }
            finally
            {
                if (db.Database.IsSqlServer())
                {
                    await db.Database.ExecuteSqlInterpolatedAsync($"EXEC sys.sp_releaseapplock @Resource={"customer-scenario:" + message.CompanyId.ToString("D")}, @LockOwner='Session';", CancellationToken.None);
                    await db.Database.CloseConnectionAsync();
                }
            }
        }, ct);
    }

    private async Task ReceiptAsync(TestCompanyRun r, string stepKey, CancellationToken ct)
    {
        var p = Parameters(r);
        var s = r.Steps.Single(x => x.Key == stepKey);
        var sourceId = s.Records.Single(x => x.RecordType == "simulated_bank_transaction").RecordId;
        var synthetic = await db.Set<SimulatedBankTransaction>().IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == r.CompanyId && x.Id == sourceId, ct);
        var binding = await db.Set<SimulatedBankBinding>().IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == r.CompanyId && x.Id == p.BindingId, ct);
        await routes.CheckAsync(r.CompanyId, binding.Id, binding.AccountId, ct);
        var bankId = await db.BankFeedSourceTransactions.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == r.CompanyId && x.StableIdentity == "simulated:" + sourceId.ToString("N") &&
                db.BankFeedCheckpoints.IgnoreQueryFilters().Any(c => c.CompanyId == r.CompanyId && c.Id == x.CheckpointId && c.ConnectionId == binding.Id && c.CompanyBankAccountId == binding.AccountId))
            .Select(x => x.BankTransactionId).SingleOrDefaultAsync(ct);
        if (!bankId.HasValue)
        {
            var health = await feed.GetHealthAsync(r.CompanyId, ct);
            var checkpoint = health.Accounts.SingleOrDefault(x => x.ConnectionId == binding.Id && x.CompanyBankAccountId == binding.AccountId);
            await feed.RequestSynchronizationAsync(new(r.CompanyId, checkpoint?.CheckpointId, r.ActorUserId, r.CorrelationId), ct);
            s.Wait("bank_feed", "The simulated input is retained. Await the ordinary feed import; repair feed readiness and resume this run if needed."); await db.SaveChangesAsync(ct); return;
        }
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await LockGenerationAsync(r.CompanyId, ct); await CurrentGenerationAsync(r.CompanyId, r.ExecutionGeneration, ct);
            await RequireOwnerAsync(r.CompanyId, r.ActorUserId, ct);
            // Recheck the binding in the settlement transaction, as well as at feed access.
            await routes.CheckAsync(r.CompanyId, binding.Id, binding.AccountId, ct);
            var current = await LoadAsync(r.CompanyId, r.Id, ct); var step = current.Steps.Single(x => x.Key == stepKey);
            if (step.Status == "completed") { await tx.CommitAsync(ct); return; }
            var invoice = await RequireInvoiceAsync(r.CompanyId, p.InvoiceId, ct);
            var transaction = await db.BankTransactions.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == r.CompanyId && x.Id == bankId, ct);
            Add(step, "bank_transaction", transaction.Id);
            if (transaction.BankAccountId != binding.AccountId || transaction.Amount != synthetic.Amount || transaction.Currency != synthetic.Currency || transaction.ReferenceText != synthetic.Reference ||
                transaction.BookingDate != synthetic.BookedUtc || transaction.ValueDate != synthetic.BookedUtc || transaction.ReferenceText != invoice.InvoiceNumber || transaction.Currency != invoice.Currency)
            {
                step.Wait("receipt_match_required", "The imported amount, account, currency, reference or value date does not match the invoice input. Review it through ordinary bank reconciliation.");
                await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return;
            }
            if (transaction.ReconciledAmount != 0)
            {
                step.Wait("receipt_already_reconciled", "This feed row was reconciled outside this scenario. Review its ordinary records; it will not be allocated twice.");
                await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return;
            }
            var payment = await payments.CreatePaymentAsync(new(r.CompanyId, new("incoming", transaction.Amount, transaction.Currency,
                transaction.ValueDate, "bank_transfer", "completed", invoice.InvoiceNumber)), ct);
            var allocation = await payments.CreateAllocationAsync(new(r.CompanyId, new(payment.Id, invoice.Id, null,
                transaction.Amount, transaction.Currency, $"customer-receipt:{r.Id:N}:{stepKey}"), r.ActorUserId, r.CorrelationId), ct);
            await reconciliation.ReconcileAsync(new(r.CompanyId, transaction.Id, [new(payment.Id, transaction.Amount)], r.ActorUserId,
                transaction.SourceVersion, IdempotencyKey: $"customer-bank:{r.Id:N}:{stepKey}", CorrelationId: r.CorrelationId), ct);
            Add(step, "payment", payment.Id); Add(step, "payment_allocation", allocation.Id);
            if (allocation.SettlementLedgerEntryId.HasValue) Add(step, "ledger_entry", allocation.SettlementLedgerEntryId.Value);
            var journalIds = await db.BankTransactionCashLedgerLinks.IgnoreQueryFilters().Where(x => x.CompanyId == r.CompanyId && x.BankTransactionId == transaction.Id).Select(x => x.LedgerEntryId).ToListAsync(ct);
            foreach (var id in journalIds) Add(step, "ledger_entry", id);
            step.Complete(); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        });
    }

    private async Task OverdueAsync(TestCompanyRun r, string key, CancellationToken ct)
    {
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await LockGenerationAsync(r.CompanyId, ct); await CurrentGenerationAsync(r.CompanyId, r.ExecutionGeneration, ct);
            await RequireOwnerAsync(r.CompanyId, r.ActorUserId, ct);
            var p = Parameters(r); var invoice = await RequireInvoiceAsync(r.CompanyId, p.InvoiceId, ct);
            // PrepareReminder owns the real due-date, materiality, holds and stage
            // policy. It also prepares the normal case and required approval.
            var draft = await collections.PrepareReminderAsync(new(r.CompanyId, invoice.Id, null, null,
                $"customer-overdue:{r.Id:N}", r.ActorUserId, r.CorrelationId), ct);
            var current = await LoadAsync(r.CompanyId, r.Id, ct); var s = current.Steps.Single(x => x.Key == key);
            Add(s, "collection_case", draft.CaseId); Add(s, "reminder_draft", draft.Id);
            if (draft.ApprovalRequestId.HasValue) Add(s, "approval_request", draft.ApprovalRequestId.Value);
            s.Complete(); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        });
    }
}

public sealed class TestCompanyCustomerScenarioDispatcher(IServiceScopeFactory scopes) : ITestCompanyCustomerScenarioDispatcher
{
    public async Task ProcessAsync(TestCompanyCustomerScenarioRequestedMessage message, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        using var tenant = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(message.CompanyId);
        await scope.ServiceProvider.GetRequiredService<TestCompanyCustomerScenarioService>().ProcessAsync(message, ct);
    }
}
