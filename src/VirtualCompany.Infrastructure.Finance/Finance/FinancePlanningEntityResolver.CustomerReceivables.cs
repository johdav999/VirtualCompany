using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Enums;
using static VirtualCompany.Application.Finance.FinancePlanningReferenceTypes;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class FinancePlanningEntityResolver
{
    private async Task<IReadOnlyList<FinanceEntityResolutionCandidate>> ResolveCustomerReceivablesAsync(
        Guid companyId, string entityType, string reference, CancellationToken ct)
    {
        if (!Guid.TryParse(reference, out var id) || id == Guid.Empty || !await HasAccountingViewAsync(companyId, ct))
            return [];
        var current = entityType switch
        {
            CustomerInvoiceSchedule => await _db.CustomerInvoiceSchedules.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == companyId && item.Id == id)
                .Select(item => new ReceivablesRevision(item.Version, item.TemplateHash, item.UpdatedUtc)).SingleOrDefaultAsync(ct),
            CustomerReminderDraft => await _db.CustomerReminderDrafts.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == companyId && item.Id == id)
                .Select(item => new ReceivablesRevision(item.Version, item.SourceHash, item.UpdatedUtc)).SingleOrDefaultAsync(ct),
            CustomerInvoiceCorrection => await _db.CustomerInvoiceCorrections.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == companyId && item.Id == id)
                .Select(item => new ReceivablesRevision(item.Version, item.SourceHash, item.UpdatedUtc)).SingleOrDefaultAsync(ct),
            CustomerPaymentAllocation => await _db.PaymentAllocations.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == companyId && item.Id == id && item.InvoiceId != null)
                .Select(item => new ReceivablesRevision(item.Version, item.SettlementStatus, item.UpdatedUtc)).SingleOrDefaultAsync(ct),
            CustomerCollectionCase => await _db.CustomerCollectionCases.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == companyId && item.Id == id)
                .Select(item => new ReceivablesRevision(item.Version, item.Status, item.UpdatedUtc)).SingleOrDefaultAsync(ct),
            FinanceCollectionOwner => await _db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == companyId && item.UserId == id && item.Status == CompanyMembershipStatus.Active)
                .Select(item => new ReceivablesRevision(0, item.Id.ToString(), item.UpdatedUtc)).SingleOrDefaultAsync(ct),
            _ => null
        };
        if (current is null)
            return [];

        var label = entityType switch
        {
            CustomerInvoiceSchedule => EvidenceLabel("Accessible recurring invoice schedule", "Tillgängligt faktureringsschema"),
            CustomerReminderDraft => EvidenceLabel("Accessible payment reminder", "Tillgänglig betalningspåminnelse"),
            CustomerInvoiceCorrection => EvidenceLabel("Accessible invoice correction", "Tillgänglig fakturakorrigering"),
            CustomerPaymentAllocation => EvidenceLabel("Accessible customer payment allocation", "Tillgänglig fördelning av kundbetalning"),
            FinanceCollectionOwner => EvidenceLabel("Active company member", "Aktiv företagsmedlem"),
            _ => EvidenceLabel("Accessible collection case", "Tillgängligt inkassoärende")
        };
        var sourceVersion = FormattableString.Invariant($"{current.Version}:{current.Evidence}:{current.UpdatedUtc.Ticks}");
        return [new(entityType, id.ToString("D"), $"{entityType}:{id:D}", sourceVersion,
            (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime, label)];
    }

    private sealed record ReceivablesRevision(long Version, string Evidence, DateTime UpdatedUtc);
}
