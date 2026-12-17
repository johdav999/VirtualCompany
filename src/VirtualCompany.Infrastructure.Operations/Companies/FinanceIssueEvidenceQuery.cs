using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using static VirtualCompany.Application.Finance.FinanceIssueKinds;

namespace VirtualCompany.Infrastructure.Companies;

internal sealed class FinanceIssueEvidenceQuery(
    VirtualCompanyDbContext db, IFinanceOperationalReportService reports,
    IApprovalRequestService approvals, TimeProvider clock)
{
    internal async Task<IReadOnlyList<Source>> ListAsync(Guid companyId, string kind, int take, CancellationToken ct)
    {
        if (kind == CashRisk)
            return (await CashAsync(companyId, null, ct)).Where(item => item.Active).Take(take).ToArray();

        if (kind == StaleApproval)
        {
            var pending = await ApprovalRows(companyId).Where(row => row.Status == ApprovalRequestStatus.Pending)
                .OrderBy(row => row.CreatedUtc).ThenBy(row => row.Id).Take(50).ToArrayAsync(ct);
            var stale = new List<Source>();
            foreach (var approval in pending)
            {
                if (await ApprovalSourceAsync(approval, ct) is { Active: true } item)
                    stale.Add(item);
                if (stale.Count >= take)
                    break;
            }
            return stale;
        }

        return await Rows(companyId, kind).Where(item => item.Active)
            .OrderByDescending(item => item.UpdatedUtc).ThenBy(item => item.Id).Take(take).ToArrayAsync(ct);
    }

    internal async Task<Source?> FindAsync(Guid companyId, string kind, Guid sourceId, string? currency, CancellationToken ct)
    {
        if (kind == CashRisk)
            return sourceId == companyId && currency is not null
                ? (await CashAsync(companyId, currency, ct)).SingleOrDefault()
                : null;

        if (kind == StaleApproval)
        {
            var approval = await ApprovalRows(companyId).SingleOrDefaultAsync(row => row.Id == sourceId, ct);
            return approval is not null ? await ApprovalSourceAsync(approval, ct) : null;
        }

        return await Rows(companyId, kind).SingleOrDefaultAsync(item => item.Id == sourceId, ct);
    }

    private IQueryable<Source> Rows(Guid companyId, string kind) => kind switch
    {
        DuplicateImport => db.BankStatementImportJobRows.AsNoTracking().Where(row => row.CompanyId == companyId)
            .Select(row => new Source
            {
                Kind = DuplicateImport, Id = row.Id, ParentId = row.JobId, Currency = row.Currency, Amount = row.Amount,
                UpdatedUtc = row.ProcessedUtc ?? row.CreatedUtc, State = row.ConflictDecision ?? row.Outcome,
                Active = row.Outcome == BankStatementImportRowOutcomes.Duplicate && row.ConflictDecision == null,
                RowNumber = row.RowNumber
            }),
        MissingDocument => db.FinanceBills.AsNoTracking().Where(row => row.CompanyId == companyId)
            .Select(row => new Source
            {
                Kind = MissingDocument, Id = row.Id, Currency = row.Currency, Amount = row.Amount,
                Reference = row.BillNumber, State = row.PostingStatus, UpdatedUtc = row.UpdatedUtc,
                Active = row.PostingStatus == FinanceDocumentPostingStatuses.Draft &&
                    (row.DocumentId == null || !db.CompanyKnowledgeDocuments.Any(document =>
                        document.CompanyId == companyId && document.Id == row.DocumentId))
            }),
        FailedDelivery => EmailFailures(companyId).Concat(ElectronicFailures(companyId)),
        UnmatchedEntry => db.BankTransactions.AsNoTracking().Where(row => row.CompanyId == companyId)
            .Select(row => new Source
            {
                Kind = UnmatchedEntry, Id = row.Id, Currency = row.Currency, Amount = row.Amount,
                UpdatedUtc = row.UpdatedUtc, State = row.Status,
                Active = row.Status == BankTransactionReconciliationStatuses.Unreconciled ||
                    row.Status == BankTransactionReconciliationStatuses.PartiallyReconciled
            }),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private IQueryable<Source> EmailFailures(Guid companyId) =>
        db.CustomerInvoiceEmailDeliveries.AsNoTracking().Where(row => row.CompanyId == companyId)
            .Select(row => new Source
            {
                Kind = FailedDelivery, Id = row.Id, ParentId = row.InvoiceId, State = row.Status,
                UpdatedUtc = row.UpdatedUtc,
                Active = row.Status == CustomerInvoiceDeliveryStatuses.ReconciliationRequired ||
                    row.Status == CustomerInvoiceDeliveryStatuses.Failed &&
                    !db.CustomerInvoiceEmailDeliveries.Any(retry => retry.CompanyId == companyId &&
                        retry.InvoiceId == row.InvoiceId && retry.ArtifactHash == row.ArtifactHash &&
                        retry.RecipientSnapshotHash == row.RecipientSnapshotHash &&
                        retry.UpdatedUtc > row.UpdatedUtc &&
                        (retry.Status == CustomerInvoiceDeliveryStatuses.Accepted || retry.Status == CustomerInvoiceDeliveryStatuses.Delivered))
            });

    private IQueryable<Source> ElectronicFailures(Guid companyId) =>
        db.CustomerInvoiceElectronicDeliveries.AsNoTracking().Where(row => row.CompanyId == companyId)
            .Select(row => new Source
            {
                Kind = FailedDelivery, Id = row.Id, ParentId = row.InvoiceId, State = row.Status,
                UpdatedUtc = row.UpdatedUtc,
                Active = row.Status == CustomerInvoiceElectronicDeliveryStatuses.ReconciliationRequired ||
                    (row.Status == CustomerInvoiceElectronicDeliveryStatuses.Failed || row.Status == CustomerInvoiceElectronicDeliveryStatuses.Rejected) &&
                    !db.CustomerInvoiceElectronicDeliveries.Any(retry => retry.CompanyId == companyId &&
                        retry.InvoiceId == row.InvoiceId && retry.ArtifactHash == row.ArtifactHash &&
                        retry.ParticipantScheme == row.ParticipantScheme && retry.ParticipantIdentifier == row.ParticipantIdentifier &&
                        retry.UpdatedUtc > row.UpdatedUtc &&
                        (retry.Status == CustomerInvoiceElectronicDeliveryStatuses.Accepted ||
                         retry.Status == CustomerInvoiceElectronicDeliveryStatuses.Delivered))
            });

    private IQueryable<ApprovalRequest> ApprovalRows(Guid companyId)
    {
        var financeTargets = new[]
        {
            ApprovalTargetEntityType.ManualJournalDraft.ToStorageValue(),
            ApprovalTargetEntityType.SupplierBillAccounting.ToStorageValue(),
            ApprovalTargetEntityType.CustomerInvoiceAccounting.ToStorageValue(),
            ApprovalTargetEntityType.CustomerInvoiceDraft.ToStorageValue(),
            ApprovalTargetEntityType.PaymentBatch.ToStorageValue()
        };
        return db.ApprovalRequests.AsNoTracking().Where(approval => approval.CompanyId == companyId &&
            (financeTargets.Contains(approval.TargetEntityType) || db.ToolExecutionAttempts.Any(attempt =>
                attempt.CompanyId == companyId && attempt.Id == approval.ToolExecutionAttemptId && attempt.Scope == "finance")));
    }

    private async Task<Source?> ApprovalSourceAsync(ApprovalRequest approval, CancellationToken ct)
    {
        try
        {
            var current = await approvals.GetAsync(approval.CompanyId, approval.Id, ct);
            var binding = approval.ThresholdContext.GetValueOrDefault("approvalBinding") as JsonObject;
            var expires = current.Review?.ExpiresAt ??
                (binding is null ? null : FinanceApprovalContinuationBinding.ReadBindingUtc(binding, "expiresUtc"));
            var expired = current.Status == "pending" && expires is { } deadline && deadline <= clock.GetUtcNow().UtcDateTime;
            var changed = current.Status == "pending" && current.Review?.ProposalChanged == true;
            return new Source
            {
                Kind = StaleApproval, Id = approval.Id, UpdatedUtc = approval.UpdatedUtc,
                State = changed ? "proposal_changed" : expired ? "expired" : current.Status,
                Active = expired || changed
            };
        }
        catch (Exception ex) when (ex is KeyNotFoundException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task<Source[]> CashAsync(Guid companyId, string? currency, CancellationToken ct)
    {
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var forecast = await reports.GetAsync(new(companyId, day, Currency: currency), ct);
        return forecast.Totals.Where(total => total.ProjectedCash.HasValue).Select(total => new Source
        {
            Kind = CashRisk, Id = companyId, Currency = total.Currency, Amount = total.ProjectedCash,
            UpdatedUtc = forecast.AsOfDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            State = total.ProjectedCash < 0 ? "projected_shortfall" : "no_projected_shortfall",
            Active = total.ProjectedCash < 0
        }).ToArray();
    }

    internal sealed record Source
    {
        public required string Kind { get; init; }
        public required Guid Id { get; init; }
        public Guid? ParentId { get; init; }
        public string? Reference { get; init; }
        public int? RowNumber { get; init; }
        public string? Currency { get; init; }
        public decimal? Amount { get; init; }
        public required DateTime UpdatedUtc { get; init; }
        public required string State { get; init; }
        public required bool Active { get; init; }
    }
}
