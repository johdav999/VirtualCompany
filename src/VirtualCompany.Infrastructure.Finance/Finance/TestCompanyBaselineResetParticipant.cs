using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Infrastructure.Finance;

public sealed class TestCompanyBaselineResetParticipant(VirtualCompanyDbContext db) : ITestCompanyResetParticipant, ITestCompanyResetScopeContributor
{
    public string Key => "finance.synthetic-baseline";
    private static readonly IReadOnlyDictionary<Type, string> Types = new Dictionary<Type, string>
    {
        [typeof(AccountingConfiguration)] = "accounting_configuration", [typeof(FinancePolicyConfiguration)] = "finance_policy_configuration",
        [typeof(FinanceAccount)] = "finance_account", [typeof(AccountingConfigurationAccountRole)] = "accounting_role",
        [typeof(FinanceBalance)] = "finance_balance", [typeof(FiscalPeriod)] = "fiscal_period",
        [typeof(StatutoryDocumentSeries)] = "statutory_document_series", [typeof(CompanyStatutoryProfile)] = "company_statutory_profile",
        [typeof(FinanceCounterparty)] = "finance_counterparty", [typeof(CustomerBillingProfile)] = "customer_billing_profile",
        [typeof(CustomerBillingProfileVersion)] = "customer_billing_profile_version", [typeof(FinanceInvoice)] = "finance_invoice",
        [typeof(FinanceBill)] = "finance_bill", [typeof(FinanceTransaction)] = "finance_transaction"
    };
    public IReadOnlyCollection<Type> CoveredEntityTypes => Types.Keys.ToArray();
    public async Task<TestCompanyResetParticipantPreview> PreviewAsync(TestCompanyExecutionEnvelope e, CancellationToken ct)
    {
        var evidence = await db.TestCompanyRunRecords.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == e.CompanyId &&
            db.TestCompanyRuns.IgnoreQueryFilters().Any(r => r.CompanyId == e.CompanyId && r.Id == x.RunId && r.Kind == "population" &&
                r.ExecutionGeneration == e.Generation && r.Status == "completed")).ToListAsync(ct);
        var managed = new List<string>(); var blockers = new List<string>(); var snapshots = new List<string>();
        if (await db.CompanyBankAccounts.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == e.CompanyId, ct))
            blockers.Add("native_bank_account_ledger_dependency_requires_fresh_company");
        foreach (var (type, key) in Types.OrderBy(x => x.Value))
        {
            var rows = await TestCompanyResetInventory.ReadAsync(db, type, e.CompanyId, ct);
            if (rows.Count > 10000) blockers.Add("reset_scope_limit:" + key);
            var ids = evidence.Where(x => x.RecordType == key).Select(x => x.RecordId).ToHashSet();
            foreach (var row in rows)
            {
                var id = (Guid)type.GetProperty("Id")!.GetValue(row)!;
                if (!ids.Contains(id)) blockers.Add("unowned_finance_record:" + key + ":" + id);
                else managed.Add(key + ":" + id);
                var immutable = row switch
                {
                    FinanceInvoice i => evidence.Any(x => x.RecordType == "finance_invoice" && x.RecordId == i.Id && x.Purpose == TestCompanyHistoricalInvoicePolicy.CompletedPurpose)
                        ? !TestCompanyHistoricalInvoicePolicy.IsUnchangedCompletedSample(i)
                        : i.Status != "draft" || i.PostingStatus != "draft" || i.PaidAmount != 0 || i.DocumentId != null || i.SourceDraftId != null,
                    FinanceBill b => b.Status != "draft" || b.PostingStatus != "draft" || b.PaidAmount != 0 || b.DocumentId != null || b.SourceDetectedBillId != null,
                    FiscalPeriod p => p.IsClosed || p.IsReportingLocked,
                    AccountingConfiguration c => c.SetupState != "incomplete" || c.Authority != "internal_ledger",
                    CompanyStatutoryProfile p => p.IsUserAttested || p.SwedishOrganisationNumber != null,
                    _ => false
                };
                if (immutable) blockers.Add("immutable_finance_dependency:" + key + ":" + id);
            }
            if (ids.Count != rows.Count) blockers.Add("baseline_provenance_mismatch:" + key);
            snapshots.Add(key + ":" + TestCompanyResetInventory.Snapshot(db, type, rows));
        }
        return new(Key, blockers.Count == 0, TestCompanyPopulationTemplateV1.Hash(string.Join('\n', snapshots)), managed.Order().ToArray(),
            ["Prior run provenance, approvals, audit and external history are retained. Unchanged completed invoice samples can reset; native, altered or unowned records block reset."], blockers);
    }
    public async Task QuiesceAsync(TestCompanyExecutionEnvelope e, Guid resetId, CancellationToken ct)
    {
        await RequireGrantAsync(e, resetId, ct);
        var p = await PreviewAsync(e, ct); if (!p.Supported) throw new TestCompanyException("reset_finance_blocked", string.Join(", ", p.Blockers));
    }
    public async Task RestoreAsync(TestCompanyExecutionEnvelope e, Guid resetId, string stage, CancellationToken ct)
    {
        if (stage != "remove_synthetic_baseline") throw new TestCompanyException("reset_stage_unsupported", "Unsupported Finance restoration stage.");
        await QuiesceAsync(e, resetId, ct);
        // All records were proven against completed population provenance; EF orders
        // deletion by the actual foreign-key graph without disabling integrity checks.
        foreach (var type in Types.Keys) db.RemoveRange(await TestCompanyResetInventory.ReadAsync(db, type, e.CompanyId, ct));
        await db.SaveChangesAsync(ct);
    }
    public Task RecoverAsync(TestCompanyExecutionEnvelope e, Guid id, string stage, CancellationToken ct) => RestoreAsync(e, id, stage, ct);
    private async Task RequireGrantAsync(TestCompanyExecutionEnvelope e, Guid id, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null || TestCompanyResetContext.Current != id ||
            !await db.TestCompanyResetOperations.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == e.CompanyId && x.Id == id && x.ActorUserId == e.ActorUserId && x.SourceGeneration == e.Generation, ct) ||
            !await db.TestCompanyProfiles.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == e.CompanyId && x.ActiveResetId == id && x.ExecutionGeneration == e.Generation && x.ExecutionLifecycle == "fenced", ct))
            throw new TestCompanyException("reset_grant_required", "The reset must own this fenced transaction before Finance removal.");
    }
}
