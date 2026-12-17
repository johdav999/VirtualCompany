using System.Globalization;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using static VirtualCompany.Application.Finance.FinancePlanningReferenceTypes;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class FinancePlanningEntityResolver
{
    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveAreaRecordAsync(
        Guid companyId, string kind, string reference, CancellationToken ct)
    {
        if (!Guid.TryParse(reference, out var id) || id == Guid.Empty || !await HasAccountingViewAsync(companyId, ct))
            return [];

        var records = kind switch
        {
            SupplierSubscription => _db.SupplierSubscriptions.AsNoTracking().Where(row => row.CompanyId == companyId && row.Id == id)
                .Select(row => row.UpdatedUtc),
            SupplierSubscriptionProposal => _db.SupplierSubscriptionIntakeProposals.AsNoTracking().Where(row => row.CompanyId == companyId && row.Id == id)
                .Select(row => row.UpdatedUtc),
            PaymentBatch => _db.PaymentBatches.AsNoTracking().Where(row => row.CompanyId == companyId && row.Id == id)
                .Select(row => row.UpdatedUtc),
            StatementImport => _db.BankStatementImportJobs.AsNoTracking().Where(row => row.CompanyId == companyId && row.Id == id)
                .Select(row => row.UpdatedUtc),
            ReconciliationGroup => _db.AdvancedReconciliationGroups.AsNoTracking().Where(row => row.CompanyId == companyId && row.Id == id)
                .Select(row => row.UpdatedUtc),
            ManualJournalDraft => _db.ManualJournalDrafts.AsNoTracking().Where(row => row.CompanyId == companyId && row.Id == id)
                .Select(row => row.UpdatedUtc),
            CloseInstance => _db.AccountingCloseInstances.AsNoTracking().Where(row => row.CompanyId == companyId && row.Id == id)
                .Select(row => row.UpdatedUtc),
            FinanceIssueFollowUp => _db.WorkTasks.AsNoTracking().Where(row => row.CompanyId == companyId && row.Id == id &&
                row.Type == FinanceIssueAgentToolIds.WorkType).Select(row => row.UpdatedUtc),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        var updated = await records.Select(value => (DateTime?)value).SingleOrDefaultAsync(ct);
        return updated is not { } timestamp ? [] :
        [
            new(kind, id.ToString("D"), $"{kind}:{id:D}", timestamp.Ticks.ToString(CultureInfo.InvariantCulture), timestamp,
                EvidenceLabel("Accessible Finance record", "Tillgänglig ekonomipost"))
        ];
    }
}
