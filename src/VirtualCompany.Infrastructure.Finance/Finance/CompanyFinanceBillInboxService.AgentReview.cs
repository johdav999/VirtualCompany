using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class CompanyFinanceBillInboxService
{
    public async Task<SupplierBillInboxAgentReview?> ReadAgentReviewAsync(
        GetFinanceBillInboxDetailQuery query, CancellationToken cancellationToken)
    {
        EnsureTenant(query.CompanyId);
        var bill = await _dbContext.DetectedBills.IgnoreQueryFilters().AsNoTracking()
            .Include(item => item.DuplicateCheck)
            .SingleOrDefaultAsync(item => item.CompanyId == query.CompanyId && item.Id == query.BillId, cancellationToken);
        if (bill is null)
            return null;

        var state = await _dbContext.FinanceBillReviewStates.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == query.CompanyId && item.DetectedBillId == bill.Id, cancellationToken);
        var operationalBill = await _dbContext.FinanceBills.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == bill.CompanyId && item.SourceDetectedBillId == bill.Id)
            .Select(item => new { item.Id, item.DocumentId }).SingleOrDefaultAsync(cancellationToken);
        var operationalBillId = operationalBill?.Id;
        var source = await ReadExactAgentSourceAsync(bill, cancellationToken);
        var sourceFingerprint = AgentSourceFingerprint(source, bill.SourceAttachmentId);
        var pdf = source?.Attachment is { SourceType: BillSourceType.PdfAttachment } attachment &&
            MailboxAttachmentHash.HasRetainedContentSha256(attachment)
                ? new SupplierBillMailboxPdfEvidence(attachment.Id, attachment.ContentHash, operationalBill?.DocumentId) : null;
        var status = FinanceBillInboxStatuses.Normalize(ResolveInboxStatus(bill, state));
        var warnings = ParseValidationWarnings(bill);
        var codes = warnings.Where(warning => !warning.IsResolved)
            .Select(warning => warning.Code).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var hasDuplicate = bill.DuplicateCheck?.IsDuplicate == true;
        var canReview = status is FinanceBillInboxStatuses.Detected or FinanceBillInboxStatuses.Extracted or
            FinanceBillInboxStatuses.NeedsReview or FinanceBillInboxStatuses.ProposedForApproval;
        var valid = !HasUnresolvedValidationFailures(bill, warnings);
        var canApprove = canReview && valid && sourceFingerprint is not null && !hasDuplicate;

        var authority = await EvaluateFortnoxAuthorityAsync(bill, cancellationToken);
        var connection = await _dbContext.FinanceIntegrationConnections.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == bill.CompanyId && item.ProviderKey == FinanceIntegrationProviderKeys.Fortnox &&
                item.Status == FinanceIntegrationConnectionStatuses.Connected)
            .OrderByDescending(item => item.ConnectedUtc ?? item.UpdatedUtc)
            .ThenBy(item => item.Id)
            .Select(item => new { item.Id, item.UpdatedUtc })
            .FirstOrDefaultAsync(cancellationToken);
        var providerBlocker = !authority.IsAllowed ? authority.ReasonCode ?? "provider_posting_blocked_by_authority" :
            connection is null ? "provider_connection_required" :
            status != FinanceBillInboxStatuses.Approved || operationalBillId is null ? "business_approval_required" :
            !valid ? "bill_validation_required" :
            hasDuplicate ? "duplicate_review_required" :
            sourceFingerprint is null ? "source_evidence_required" : null;
        var registration = connection is not null && authority.IsAllowed
            ? await BuildFortnoxRegistrationStateAsync(bill.CompanyId, bill, providerBlocker is null, "", cancellationToken)
            : null;
        var supplier = connection is null || providerBlocker is not null
            ? null
            : await TryResolveFortnoxSupplierNumberAsync(bill.CompanyId, connection.Id, bill, cancellationToken);
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            bill.CompanyId, bill.Id, bill.UpdatedUtc, bill.SupplierName, bill.SupplierOrgNumber, bill.InvoiceNumber,
            bill.InvoiceDateUtc, bill.DueDateUtc, bill.Currency, bill.TotalAmount, bill.VatAmount, bill.PaymentReference,
            bill.Bankgiro, bill.Plusgiro, bill.Iban, bill.Bic, bill.ValidationIssuesJson,
            stateId = state?.Id, reviewUpdatedUtc = state?.UpdatedUtc, status, operationalBill,
            sourceFingerprint, bill.DuplicateCheckId, hasDuplicate, duplicateMatches = bill.DuplicateCheck?.MatchedBillIdsJson,
            authority.AuthorityPeriodId, authority.Authority, authority.ProviderKey, authority.IsAllowed,
            connection, supplierNumber = supplier?.SupplierNumber
        })));

        return new(bill.Id, bill.InvoiceNumber ?? bill.Id.ToString("D"), bill.SupplierName, bill.TotalAmount,
            bill.VatAmount, bill.Currency, bill.InvoiceDateUtc, bill.DueDateUtc, status, operationalBillId,
            sourceFingerprint is not null, hasDuplicate, canReview, canApprove,
            providerBlocker is null && registration?.CanRequest == true, providerBlocker, hash, codes, registration, pdf);
    }

    public async Task<SupplierBillInboxAgentReviewReceipt> ApplyAgentReviewAsync(
        ApplySupplierBillInboxAgentReviewCommand command, CancellationToken cancellationToken)
    {
        EnsureTenant(command.CompanyId);
        if (!SupplierBillIntakeAgentTools.IsBusinessAction(command.Action) ||
            command.ActorUserId == Guid.Empty || command.OriginatingApprovalId == Guid.Empty ||
            string.IsNullOrWhiteSpace(command.Rationale) || string.IsNullOrWhiteSpace(command.ExpectedReviewHash))
            throw new ArgumentException("The selected review action requires an actor, reason, and reviewed evidence.");

        var strategy = _dbContext.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, cancellationToken);
            var historyAction = command.Action == SupplierBillIntakeAgentTools.RequestClarification ? "clarification_requested" : command.Action;
            var existing = await _dbContext.FinanceBillReviewActions.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(item => item.CompanyId == command.CompanyId && item.DetectedBillId == command.InboxItemId &&
                    item.Id == command.OriginatingApprovalId && item.Action == historyAction &&
                    item.ActorUserId == command.ActorUserId, cancellationToken);
            if (existing is not null)
                return new SupplierBillInboxAgentReviewReceipt(command.InboxItemId, existing.Id, existing.NewStatus,
                    await ReadOperationalBillIdAsync(command.CompanyId, command.InboxItemId, cancellationToken));

            var reviewed = await ReadAgentReviewAsync(new(command.CompanyId, command.InboxItemId), cancellationToken)
                ?? throw new KeyNotFoundException("Supplier bill inbox item was not found.");
            if (!string.Equals(reviewed.ReviewHash, command.ExpectedReviewHash, StringComparison.Ordinal))
                throw new InvalidOperationException("The reviewed supplier bill evidence changed.");
            if (!reviewed.CanReview || (command.Action == SupplierBillIntakeAgentTools.Approve && !reviewed.CanApprove))
                throw new InvalidOperationException("The supplier bill is not ready for this review action.");

            FinanceBillReviewActionResultDto result;
            if (command.Action == SupplierBillIntakeAgentTools.Approve)
                result = await ApproveOnceAsync(new(command.CompanyId, command.InboxItemId, command.ActorUserId,
                    command.ActorDisplayName, command.Rationale) { RetainedReviewActionId = command.OriginatingApprovalId }, cancellationToken);
            else
            {
                var reject = command.Action == SupplierBillIntakeAgentTools.Reject;
                result = await ExecuteReviewTransitionOnceAsync(command.CompanyId, command.InboxItemId, command.ActorUserId,
                    command.ActorDisplayName, command.Rationale, historyAction,
                    reject ? FinanceBillInboxStatuses.Rejected : FinanceBillInboxStatuses.NeedsReview,
                    reject ? "finance.bill_inbox.rejected" : "finance.bill_inbox.clarification_requested",
                    reject ? AuditEventOutcomes.Rejected : AuditEventOutcomes.Requested,
                    blockOnValidationFailures: false, cancellationToken, command.OriginatingApprovalId);
            }

            await transaction.CommitAsync(cancellationToken);
            return new SupplierBillInboxAgentReviewReceipt(command.InboxItemId, command.OriginatingApprovalId,
                FinanceBillInboxStatuses.Normalize(result.NewStatus), result.OperationalBillId);
        });
    }

    private Task<Guid?> ReadOperationalBillIdAsync(Guid companyId, Guid inboxItemId, CancellationToken cancellationToken) =>
        _dbContext.FinanceBills.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.SourceDetectedBillId == inboxItemId)
            .Select(item => (Guid?)item.Id)
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<AgentMailboxSource?> ReadExactAgentSourceAsync(DetectedBill bill, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(bill.SourceEmailId))
            return null;

        var sourceMessageId = bill.SourceEmailId.Trim();
        var hasSnapshotId = Guid.TryParse(sourceMessageId, out var snapshotId);
        var snapshot = await _dbContext.EmailMessageSnapshots.IgnoreQueryFilters().AsNoTracking()
            .Include(item => item.Attachments)
            .Where(item => item.CompanyId == bill.CompanyId &&
                ((hasSnapshotId && item.Id == snapshotId) || item.ExternalMessageId == sourceMessageId))
            .OrderByDescending(item => hasSnapshotId && item.Id == snapshotId)
            .ThenByDescending(item => item.CreatedUtc)
            .FirstOrDefaultAsync(cancellationToken);
        if (snapshot is null)
            return null;

        if (bill.SourceAttachmentId is not { } sourceAttachmentId)
            return new(snapshot, null);
        var hasAttachmentId = Guid.TryParse(sourceAttachmentId, out var attachmentId);
        var attachment = snapshot.Attachments.FirstOrDefault(item => item.CompanyId == bill.CompanyId &&
            ((hasAttachmentId && item.Id == attachmentId) ||
                string.Equals(item.ExternalAttachmentId, sourceAttachmentId, StringComparison.Ordinal)));
        return new(snapshot, attachment);
    }

    private static string? AgentSourceFingerprint(AgentMailboxSource? source, string? sourceAttachmentId)
    {
        if (source?.Attachment is { } attachment)
            return $"{source.Snapshot.Id:N}:{attachment.Id:N}:{attachment.ContentHash}";
        if (sourceAttachmentId is not null || string.IsNullOrWhiteSpace(source?.Snapshot.UntrustedBodyText))
            return null;
        return $"{source.Snapshot.Id:N}:{Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(source.Snapshot.UntrustedBodyText)))}";
    }

    private sealed record AgentMailboxSource(EmailMessageSnapshot Snapshot, EmailAttachmentSnapshot? Attachment);
}
