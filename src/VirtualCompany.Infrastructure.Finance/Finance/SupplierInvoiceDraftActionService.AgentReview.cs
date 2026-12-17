using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class SupplierInvoiceDraftActionService
{
    private const string AgentApprovalKey = SupplierBillIntakeAgentTools.OriginatingProviderApproval;
    private const string AgentActionKey = SupplierBillIntakeAgentTools.ApprovedProviderAction;
    private const string ReviewedDraftCoding = "reviewedDraftCodingHash";

    public async Task<SupplierBillFortnoxAgentReview?> ReadAgentReviewAsync(
        Guid companyId, Guid billId, CancellationToken cancellationToken) =>
        (await LoadAgentReviewAsync(companyId, billId, cancellationToken))?.Review;

    public async Task<SupplierBillFortnoxAgentActionReceipt> ApplyAgentActionAsync(
        ApplySupplierBillFortnoxAgentActionCommand command, CancellationToken cancellationToken)
    {
        EnsureTenant(command.CompanyId);
        if (!SupplierBillIntakeAgentTools.IsDraftAction(command.Action) ||
            command.ActorUserId == Guid.Empty || command.OriginatingApprovalId == Guid.Empty ||
            string.IsNullOrWhiteSpace(command.ExpectedReviewHash))
            throw new ArgumentException("The selected Fortnox action requires a verified approval and reviewed evidence.");

        if (command.Action == SupplierBillIntakeAgentTools.AttachSource)
        {
            var reviewed = await RequireAgentReviewAsync(command, cancellationToken);
            if (_sourceAttachment is null)
                throw new InvalidOperationException("The source document attachment service is unavailable.");
            var attachment = await _sourceAttachment.RequestAttachmentAsync(new(command.CompanyId, command.BillId,
                command.ActorUserId, command.ActorDisplayName)
            {
                OriginatingApprovalId = command.OriginatingApprovalId,
                ExpectedConnectionId = reviewed.ConnectionId,
                ExpectedProviderInvoiceNumber = reviewed.Review.ProviderInvoiceNumber,
                ExpectedDocumentId = reviewed.DocumentId,
                ExpectedDocumentHash = reviewed.DocumentHash
            }, cancellationToken);
            return new(command.BillId, attachment.Id, command.Action, attachment.Status,
                attachment.Status != SupplierInvoiceSourceDocumentAttachmentStatuses.Attached);
        }

        var provider = ResolveProvider(FinanceIntegrationProviderKeys.Fortnox);
        var update = command.Action == SupplierBillIntakeAgentTools.UpdateDraft;
        var strategy = _dbContext.Database.CreateExecutionStrategy();
        var claim = await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var action = await _dbContext.SupplierInvoiceDraftActions.IgnoreQueryFilters().SingleOrDefaultAsync(
                item => item.CompanyId == command.CompanyId && item.BillId == command.BillId, cancellationToken);
            if (action is not null &&
                ReadString(action.ProviderMetadata, AgentApprovalKey) == command.OriginatingApprovalId.ToString("D") &&
                ReadString(action.ProviderMetadata, AgentActionKey) == command.Action)
                return (Action: action, Request: (SupplierInvoiceDraftActionProviderRequest?)null);

            var reviewed = await RequireAgentReviewAsync(command, cancellationToken);
            action ??= await LoadOrCreateActionAsync(command.CompanyId, command.BillId, cancellationToken);
            var request = reviewed.Request! with { ActionId = command.OriginatingApprovalId, ActorUserId = command.ActorUserId };
            action.Mark(update ? SupplierInvoiceDraftActionStatuses.UpdatePending : SupplierInvoiceDraftActionStatuses.BookkeepingRequested,
                FinanceIntegrationProviderKeys.Fortnox, request.ConnectionId, command.ActorUserId,
                update ? "Fortnox draft update requested." : "Fortnox bookkeeping requested.",
                new JsonObject
                {
                    [AgentApprovalKey] = command.OriginatingApprovalId.ToString("D"),
                    [AgentActionKey] = command.Action
                }, _timeProvider.GetUtcNow().UtcDateTime);
            await _dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (Action: action, Request: (SupplierInvoiceDraftActionProviderRequest?)request);
        });

        if (claim.Request is null)
            return Receipt(claim.Action.Status, claim.Action.Id);

        var result = update
            ? await provider.UpdateDraftAsync(claim.Request, cancellationToken)
            : await provider.BookkeepAsync(claim.Request, cancellationToken);
        result.ProviderMetadata[AgentApprovalKey] = command.OriginatingApprovalId.ToString("D");
        result.ProviderMetadata[AgentActionKey] = command.Action;
        if (result.Status == SupplierInvoiceDraftActionStatuses.Updated)
            result.ProviderMetadata[ReviewedDraftCoding] = HashProviderDraftCoding(claim.Request);
        var retained = await RecordProviderResultAsync(command.CompanyId, claim.Action, result,
            update ? "supplier_invoice_draft_update" : "supplier_invoice_bookkeeping", cancellationToken);
        return Receipt(retained.Status, retained.Id);

        SupplierBillFortnoxAgentActionReceipt Receipt(string status, Guid actionId) =>
            new(command.BillId, actionId, command.Action, status, status != (update
                ? SupplierInvoiceDraftActionStatuses.Updated : SupplierInvoiceDraftActionStatuses.Booked));
    }

    private async Task<AgentDraftReview> RequireAgentReviewAsync(
        ApplySupplierBillFortnoxAgentActionCommand command, CancellationToken cancellationToken)
    {
        var reviewed = await LoadAgentReviewAsync(command.CompanyId, command.BillId, cancellationToken)
            ?? throw new KeyNotFoundException("Supplier bill was not found.");
        if (!string.Equals(command.ExpectedReviewHash, reviewed.Review.ReviewHash, StringComparison.Ordinal))
            throw new InvalidOperationException("The reviewed Fortnox supplier bill evidence changed.");
        var blocker = command.Action switch
        {
            SupplierBillIntakeAgentTools.AttachSource => reviewed.Review.AttachmentBlocker,
            SupplierBillIntakeAgentTools.UpdateDraft => reviewed.Review.UpdateBlocker,
            _ => reviewed.Review.BookingBlocker
        };
        if (blocker is not null)
            throw new InvalidOperationException(blocker);
        return reviewed;
    }

    private async Task<AgentDraftReview?> LoadAgentReviewAsync(Guid companyId, Guid billId, CancellationToken cancellationToken)
    {
        EnsureTenant(companyId);
        var bill = await _dbContext.FinanceBills.IgnoreQueryFilters().AsNoTracking()
            .Include(item => item.Counterparty).Include(item => item.Document)
            .SingleOrDefaultAsync(item => item.CompanyId == companyId && item.Id == billId, cancellationToken);
        if (bill is null)
            return null;

        var authority = _accountingAuthority is null ? null : await _accountingAuthority.EvaluateAsync(
            new(companyId, DateOnly.FromDateTime(bill.ReceivedUtc), AccountingAuthorityOperationValues.ProviderAuthoritativeWrite,
                FinanceIntegrationProviderKeys.Fortnox), cancellationToken);
        var references = await _dbContext.FinanceExternalReferences.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.InternalRecordId == billId &&
                item.EntityType == "supplier_invoice" && item.ProviderKey == FinanceIntegrationProviderKeys.Fortnox &&
                _dbContext.FinanceIntegrationConnections.IgnoreQueryFilters().Any(connection => connection.CompanyId == companyId &&
                    connection.Id == item.ConnectionId && connection.ProviderKey == FinanceIntegrationProviderKeys.Fortnox &&
                    connection.Status == FinanceIntegrationConnectionStatuses.Connected))
            .OrderBy(item => item.Id).Take(2).ToListAsync(cancellationToken);
        var providerInvoice = references.Count == 1 ? references[0] : null;
        var source = await _dbContext.SupplierInvoiceSourceDocumentAttachments.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == companyId && item.BillId == billId, cancellationToken);
        var draft = await _dbContext.SupplierInvoiceDraftActions.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == companyId && item.BillId == billId, cancellationToken);
        var businessReview = await _dbContext.FinanceBillReviewStates.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.DetectedBillId == bill.SourceDetectedBillId)
            .Select(item => item.Status).SingleOrDefaultAsync(cancellationToken);
        var sourceRecord = await _dbContext.FinanceBills.IgnoreQueryFilters()
            .Where(item => item.CompanyId == companyId && item.Id == billId)
            .Select(item => new { SourceType = EF.Property<string?>(item, "SourceType"), ProviderKey = EF.Property<string?>(item, "ProviderKey") })
            .SingleAsync(cancellationToken);
        var providerNumber = providerInvoice?.ExternalNumber ?? providerInvoice?.ExternalId;
        var commonBlocker = authority?.IsAllowed != true ? authority?.ReasonCode ?? "provider_posting_blocked_by_authority" :
            providerInvoice is null || string.IsNullOrWhiteSpace(providerNumber) ? "provider_invoice_reference_required" :
            FinanceRecordSourcePolicy.ResolveSource(sourceRecord.SourceType ?? "", sourceRecord.ProviderKey, true) != FinanceIntegrationProviderKeys.Fortnox
                ? "provider_invoice_reference_required" :
            bill.Counterparty.CompanyId != companyId ? "provider_supplier_match_required" :
            bill.DocumentKind != FinanceDocumentKinds.SupplierInvoice ? "supplier_invoice_required" :
            bill.SourceDetectedBillId.HasValue && businessReview is not (FinanceBillInboxStatuses.Approved or FinanceBillInboxStatuses.SentToPaymentExported)
                ? "business_approval_required" : null;

        var providerRequest = commonBlocker is not null ? null : await BuildProviderRequestAsync(
            draft ?? new SupplierInvoiceDraftAction(Guid.Empty, companyId, billId, _timeProvider.GetUtcNow().UtcDateTime),
            bill, providerInvoice!.ConnectionId, null, FinanceIntegrationProviderKeys.Fortnox, cancellationToken,
            exactReference: providerInvoice, requireConfirmedCoding: true);
        var sourceHash = bill.Document?.Metadata.GetValueOrDefault(SupplierBillIntakeAgentTools.SourceDocumentChecksumKey)?.ToString();
        var hasDocument = bill.Document is { } document && document.CompanyId == companyId &&
            !string.IsNullOrWhiteSpace(sourceHash) && !string.IsNullOrWhiteSpace(document.StorageKey);
        var isAttached = source is { Status: SupplierInvoiceSourceDocumentAttachmentStatuses.Attached } &&
            source.DocumentId == bill.DocumentId && source.ConnectionId == providerInvoice?.ConnectionId;
        var draftBlocker = commonBlocker ??
            (bill.PostingStatus != FinanceDocumentPostingStatuses.Draft || IsClosedForDraftAction(bill)
                ? "provider_draft_required" :
            draft?.Status is SupplierInvoiceDraftActionStatuses.UpdatePending or SupplierInvoiceDraftActionStatuses.BookkeepingRequested or
                SupplierInvoiceDraftActionStatuses.Failed ? "provider_outcome_requires_reconciliation" :
            draft?.Status == SupplierInvoiceDraftActionStatuses.Booked ? "provider_draft_required" : null);
        var updateBlocker = draftBlocker ?? (string.IsNullOrWhiteSpace(providerRequest?.SupplierNumber) ? "provider_supplier_match_required" :
            string.IsNullOrWhiteSpace(providerRequest.AccountCode) ? "verified_expense_coding_required" :
            !hasDocument ? "source_evidence_required" :
            providerRequest.VatAmount is not decimal tax || tax < 0 || tax > bill.Amount ? "verified_tax_required" : null);
        var bookingBlocker = draftBlocker ?? (!hasDocument || !isAttached ? "provider_source_attachment_required" :
            providerRequest is null || draft?.Status != SupplierInvoiceDraftActionStatuses.Updated ||
            ReadString(draft.ProviderMetadata, ReviewedDraftCoding) != HashProviderDraftCoding(providerRequest)
                ? "provider_draft_coding_review_required" : null);
        var attachmentBlocker = commonBlocker ?? (!hasDocument ? "source_evidence_required" :
            source?.Status is SupplierInvoiceSourceDocumentAttachmentStatuses.AttachmentRequested or
                SupplierInvoiceSourceDocumentAttachmentStatuses.Failed ? "provider_outcome_requires_reconciliation" :
            isAttached ? "provider_source_already_attached" : null);
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            bill.CompanyId, bill.Id, bill.BillNumber, bill.UpdatedUtc, bill.Amount, bill.Currency, bill.PaidAmount,
            bill.PostingStatus, bill.SettlementStatus, bill.CounterpartyId, bill.DocumentKind, bill.DocumentId,
            SourceDocumentHash = sourceHash, businessReview, sourceRecord, AuthorityPeriodId = authority?.AuthorityPeriodId,
            AuthorityAllowed = authority?.IsAllowed, ProviderRef = providerInvoice?.Id, ProviderConnectionId = providerInvoice?.ConnectionId,
            ProviderUpdatedUtc = providerInvoice?.UpdatedUtc, SourceStatus = source?.Status, SourceUpdatedUtc = source?.UpdatedUtc,
            DraftStatus = draft?.Status, DraftUpdatedUtc = draft?.UpdatedUtc,
            Request = providerRequest is null ? null : providerRequest with { ActionId = Guid.Empty },
            attachmentBlocker, updateBlocker, bookingBlocker
        })));
        return new(new(bill.Id, bill.BillNumber, hash, providerNumber, source?.Status, draft?.Status,
            attachmentBlocker, updateBlocker, bookingBlocker), providerInvoice?.ConnectionId, bill.DocumentId,
            sourceHash, providerRequest);
    }

    private sealed record AgentDraftReview(SupplierBillFortnoxAgentReview Review, Guid? ConnectionId, Guid? DocumentId, string? DocumentHash,
        SupplierInvoiceDraftActionProviderRequest? Request);

    private static string HashProviderDraftCoding(SupplierInvoiceDraftActionProviderRequest request) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            request with { ActionId = Guid.Empty, ActorUserId = null })));
}
