using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class SupplierInvoicePaymentProposalService
{
    private const string PaymentReviewHashKey = "approvedBillPaymentReviewHash";

    public async Task<SupplierBillPaymentReviewDto> ReadReviewAsync(
        ReadSupplierBillPaymentReviewQuery query, CancellationToken cancellationToken)
    {
        EnsureTenant(query.CompanyId);
        var review = await ReadProposalFactsAsync(query, cancellationToken);
        var allocations = await _dbContext.PaymentAllocations.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == query.CompanyId && item.BillId == query.BillId && item.ReversedUtc == null)
            .OrderByDescending(item => item.UpdatedUtc).ThenBy(item => item.Id).Take(12)
            .Select(item => new SupplierBillAllocationEvidenceDto(item.PaymentId, item.AllocatedAmount,
                item.Currency, item.SettlementStatus)).ToListAsync(cancellationToken);
        var reconciliation = await _dbContext.AdvancedReconciliationGroups.IgnoreQueryFilters().AsNoTracking()
            .Where(group => group.CompanyId == query.CompanyId && group.Nodes.Any(node =>
                node.CompanyId == query.CompanyId && node.NodeType == AdvancedReconciliationNodeTypes.Bill && node.RecordId == query.BillId))
            .OrderByDescending(group => group.UpdatedUtc).ThenBy(group => group.Id).Take(8)
            .Select(group => new SupplierBillReconciliationEvidenceDto(group.Id, group.Status,
                group.Nodes.Where(node => node.CompanyId == query.CompanyId &&
                    node.NodeType == AdvancedReconciliationNodeTypes.BankTransaction).OrderBy(node => node.Sequence)
                    .Select(node => node.RecordId).FirstOrDefault(), group.UpdatedUtc)).ToListAsync(cancellationToken);
        return review with { Reconciliation = reconciliation, Allocations = allocations };
    }

    public async Task<SupplierInvoicePaymentProposalDto> RequestReviewedProposalAsync(
        RequestReviewedSupplierBillPaymentProposalCommand command, CancellationToken cancellationToken)
    {
        EnsureTenant(command.CompanyId);
        if (command.ActorUserId == Guid.Empty)
            throw new SupplierBillPaymentReviewException(SupplierBillPaymentReviewReasons.ActorRequired);

        SupplierInvoicePaymentProposalDto? proposal = null;
        await ExecuteInTransactionAsync(async () =>
        {
            await LockPaymentProposalAsync(command.CompanyId, command.BillId, cancellationToken);
            var replay = await ReadProposalReplayAsync(command, cancellationToken);
            if (replay is not null)
            {
                proposal = MapProposal(replay);
                return;
            }
            var current = await ReadProposalFactsAsync(new(command.CompanyId, command.BillId), cancellationToken);
            if (current.ReviewHash is null || !string.Equals(current.ReviewHash, command.ExpectedPaymentHash, StringComparison.Ordinal))
                throw new SupplierBillPaymentReviewException(current.BlockingReason ?? SupplierBillPaymentReviewReasons.StaleReview);

            proposal = await RequestProposalCoreAsync(new(command.CompanyId, command.BillId, command.ActorUserId), cancellationToken,
                command.ExpectedPaymentHash);
        }, cancellationToken, serializable: true);
        return proposal!;
    }

    private async Task<SupplierInvoicePaymentProposal?> ReadProposalReplayAsync(
        RequestReviewedSupplierBillPaymentProposalCommand command, CancellationToken cancellationToken)
    {
        var previous = await _dbContext.SupplierInvoicePaymentProposals.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == command.CompanyId && item.BillId == command.BillId && item.TaskId != null)
            .OrderByDescending(item => item.CreatedUtc).ThenByDescending(item => item.Id).FirstOrDefaultAsync(cancellationToken);
        if (previous?.TaskId is not Guid taskId)
            return null;

        var taskInput = await _dbContext.WorkTasks.IgnoreQueryFilters().AsNoTracking()
            .Where(task => task.CompanyId == command.CompanyId && task.Id == taskId)
            .Select(task => task.InputPayload).SingleOrDefaultAsync(cancellationToken);
        return taskInput?.TryGetValue(PaymentReviewHashKey, out var savedHash) == true &&
            string.Equals(savedHash?.GetValue<string>(), command.ExpectedPaymentHash, StringComparison.Ordinal) ? previous : null;
    }

    private async Task LockPaymentProposalAsync(Guid companyId, Guid billId, CancellationToken cancellationToken)
    {
        if (!_dbContext.Database.IsSqlServer()) return;
        var resource = $"supplier-payment-proposal:{companyId:N}:{billId:N}";
        await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @lockResult int;
            EXEC @lockResult = sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive',
                @LockOwner = 'Transaction', @LockTimeout = 5000;
            IF @lockResult < 0 THROW 51000, 'Could not lock the supplier payment proposal.', 1;
            """, cancellationToken);
    }

    private async Task<SupplierBillPaymentReviewDto> ReadProposalFactsAsync(
        ReadSupplierBillPaymentReviewQuery query, CancellationToken cancellationToken)
    {
        var bill = await _dbContext.FinanceBills.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == query.CompanyId && item.Id == query.BillId, cancellationToken)
            ?? throw new SupplierBillPaymentReviewException(SupplierBillPaymentReviewReasons.BillNotFound);
        var operatingMode = _operatingMode is null ? null : await _operatingMode.GetAsync(new(query.CompanyId), cancellationToken);
        var authority = operatingMode?.AccountingAuthority;
        var providerKey = operatingMode?.ProviderKey;
        var journal = await _dbContext.SupplierBillAccountingProfiles.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == query.CompanyId && item.BillId == query.BillId &&
                item.Status == SupplierBillAccountingStatuses.Posted)
            .Select(item => new { item.Version, item.LedgerEntryId }).SingleOrDefaultAsync(cancellationToken);
        var current = await _dbContext.SupplierInvoicePaymentProposals.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == query.CompanyId && item.BillId == query.BillId)
            .OrderByDescending(item => item.CreatedUtc).ThenByDescending(item => item.Id).FirstOrDefaultAsync(cancellationToken);
        var amount = ResolveProposalAmount(bill);
        var externalReference = operatingMode?.ProviderConnected == true && providerKey is not null
            ? await _dbContext.FinanceExternalReferences.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == query.CompanyId && item.InternalRecordId == query.BillId &&
                    item.ProviderKey == providerKey && item.Connection.CompanyId == query.CompanyId &&
                    item.Connection.Status == FinanceIntegrationConnectionStatuses.Connected &&
                    (item.EntityType == "supplier_invoice" || item.EntityType == "bill" || item.EntityType == "supplier_bill"))
                .OrderByDescending(item => item.UpdatedUtc).ThenBy(item => item.Id)
                .Select(item => new { item.Id, item.UpdatedUtc }).FirstOrDefaultAsync(cancellationToken)
            : null;
        var postingConfirmed = authority == AccountingAuthorityValues.InternalLedger
            ? journal?.LedgerEntryId is not null
            : authority == AccountingAuthorityValues.ExternalProvider && externalReference is not null &&
              bill.PostingStatus == FinanceDocumentPostingStatuses.Booked;
        var blockingReason = (bill, current) switch
        {
            ({ DocumentKind: not FinanceDocumentKinds.SupplierInvoice } or
             { PostingStatus: FinanceDocumentPostingStatuses.Cancelled } or
             { SettlementStatus: FinanceSettlementStatuses.Paid or FinanceSettlementStatuses.Credited }, _) =>
                SupplierBillPaymentReviewReasons.NotPayable,
            _ when amount == 0m || bill.Amount <= 0m => SupplierBillPaymentReviewReasons.NotPayable,
            _ when operatingMode?.IsReadyForOperationalPosting != true => SupplierBillPaymentReviewReasons.AuthorityUnavailable,
            _ when !postingConfirmed => SupplierBillPaymentReviewReasons.NotPosted,
            (_, { ExportStatus: SupplierInvoicePaymentExportStatuses.ExportRequested or SupplierInvoicePaymentExportStatuses.Exported } or
                { Status: SupplierInvoicePaymentProposalStatuses.Exported }) => SupplierBillPaymentReviewReasons.ReconcileExport,
            (_, { } existing) when !CanCreateFollowUpProposal(existing) => SupplierBillPaymentReviewReasons.ExistingProposal,
            _ => null
        };
        var hash = blockingReason is null ? Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            bill.CompanyId, bill.Id, bill.BillNumber, bill.CounterpartyId, bill.UpdatedUtc, bill.DueUtc,
            bill.Currency, invoiceAmount = bill.Amount, bill.PaidAmount, bill.DocumentKind, bill.PostingStatus, bill.SettlementStatus,
            authority, providerKey, operatingMode?.AuthorityPeriodId, outstandingAmount = amount, journal, externalReference,
            previousProposal = current is null ? null : new { current.Id, current.Status, current.UpdatedUtc, current.ExportStatus }
        }))).ToLowerInvariant() : null;

        return new(bill.Id, amount, bill.Currency, bill.DueUtc, bill.SettlementStatus,
            current?.Id, current?.ApprovalRequestId, current?.Status, current?.ExportStatus, hash, blockingReason, [], []);
    }
}
