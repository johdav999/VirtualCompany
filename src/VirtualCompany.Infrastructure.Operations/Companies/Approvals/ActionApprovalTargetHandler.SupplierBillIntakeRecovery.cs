using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using static VirtualCompany.Infrastructure.Companies.ApprovalPayloadValues;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class ActionApprovalTargetHandler
{
    private async Task<bool> TryRecoverSupplierBillIntakeAsync(
        ApprovalRequest approval, ToolExecutionAttempt attempt, CancellationToken cancellationToken)
    {
        if (attempt.ToolName == SupplierBillIntakeAgentTools.LinkSourcePdf &&
            Guid.TryParse(TryReadString(attempt.RequestPayload, "inboxItemId"), out var sourceItemId) &&
            Guid.TryParse(TryReadString(attempt.RequestPayload, "attachmentSnapshotId"), out var attachmentId) &&
            TryReadString(attempt.RequestPayload, "expectedSourceSha256") is { } sourceHash)
        {
            var linked = await _dbContext.FinanceBills.IgnoreQueryFilters().AsNoTracking()
                .Where(bill => bill.CompanyId == approval.CompanyId && bill.SourceDetectedBillId == sourceItemId &&
                    bill.Document != null && bill.Document.CompanyId == approval.CompanyId)
                .Select(bill => new { BillId = bill.Id, bill.Document }).SingleOrDefaultAsync(cancellationToken);
            var document = linked?.Document;
            if (document is null || document.SourceRef != $"finance-inbox:{sourceItemId:N}:attachment:{attachmentId:N}" ||
                document.IngestionStatus is not (CompanyKnowledgeDocumentIngestionStatus.ScanClean or
                    CompanyKnowledgeDocumentIngestionStatus.Processing or CompanyKnowledgeDocumentIngestionStatus.Processed) ||
                document.Metadata.GetValueOrDefault(SupplierBillIntakeAgentTools.OriginatingProviderApproval)?.GetValue<string>() !=
                    approval.Id.ToString("D") ||
                !string.Equals(document.Metadata.GetValueOrDefault(SupplierBillIntakeAgentTools.SourceDocumentChecksumKey)?.GetValue<string>(),
                    sourceHash, StringComparison.OrdinalIgnoreCase))
                return false;
            MarkRecovered(InternalCompanyToolContract.SupplierBillLinkedSourcePdfResult(
                new(sourceItemId, linked!.BillId, document.Id, sourceHash), approval.CompanyId));
            return true;
        }

        if (attempt.ToolName == SupplierBillIntakeAgentTools.ApplyBusinessReview &&
            Guid.TryParse(TryReadString(attempt.RequestPayload, "inboxItemId"), out var inboxItemId) &&
            TryReadString(attempt.RequestPayload, "action") is { } businessAction &&
            SupplierBillIntakeAgentTools.IsBusinessAction(businessAction))
        {
            var historyAction = businessAction == SupplierBillIntakeAgentTools.RequestClarification ? "clarification_requested" : businessAction;
            var history = await _dbContext.FinanceBillReviewActions.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == approval.CompanyId && item.DetectedBillId == inboxItemId &&
                    item.Id == approval.Id && item.Action == historyAction)
                .Select(item => new { item.Id, item.NewStatus, item.Rationale, item.ActorUserId }).SingleOrDefaultAsync(cancellationToken);
            if (history is null || history.Rationale != TryReadString(attempt.RequestPayload, "rationale") ||
                approval.ThresholdContext.GetValueOrDefault("approvalBinding") is not JsonObject binding ||
                FinanceApprovalContinuationBinding.ReadBindingGuid(binding, "initiatingUserId") is not Guid actorId ||
                history.ActorUserId != actorId)
                return false;
            var billId = await _dbContext.FinanceBills.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == approval.CompanyId && item.SourceDetectedBillId == inboxItemId)
                .Select(item => (Guid?)item.Id).SingleOrDefaultAsync(cancellationToken);
            MarkRecovered(InternalCompanyToolContract.SupplierBillBusinessReviewResult(
                new(inboxItemId, history.Id, history.NewStatus, billId), approval.CompanyId));
            return true;
        }

        if (attempt.ToolName != SupplierBillIntakeAgentTools.ApplyFortnoxDraftAction ||
            !Guid.TryParse(TryReadString(attempt.RequestPayload, "billId"), out var providerBillId) ||
            TryReadString(attempt.RequestPayload, "action") is not { } providerAction ||
            !SupplierBillIntakeAgentTools.IsDraftAction(providerAction))
            return false;

        SupplierBillFortnoxAgentActionReceipt? receipt = null;
        if (providerAction == SupplierBillIntakeAgentTools.AttachSource)
        {
            var source = await _dbContext.SupplierInvoiceSourceDocumentAttachments.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(item => item.CompanyId == approval.CompanyId && item.BillId == providerBillId, cancellationToken);
            if (source is not null && MatchesProviderReceipt(source.ProviderMetadata, approval.Id, providerAction))
                receipt = new(providerBillId, source.Id, providerAction, source.Status,
                    source.Status != SupplierInvoiceSourceDocumentAttachmentStatuses.Attached);
        }
        else
        {
            var draft = await _dbContext.SupplierInvoiceDraftActions.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(item => item.CompanyId == approval.CompanyId && item.BillId == providerBillId, cancellationToken);
            var expectedStatus = providerAction == SupplierBillIntakeAgentTools.UpdateDraft ? SupplierInvoiceDraftActionStatuses.Updated :
                SupplierInvoiceDraftActionStatuses.Booked;
            if (draft is not null && MatchesProviderReceipt(draft.ProviderMetadata, approval.Id, providerAction))
                receipt = new(providerBillId, draft.Id, providerAction, draft.Status, draft.Status != expectedStatus);
        }

        if (receipt is null)
            return false;
        var result = InternalCompanyToolContract.SupplierBillFortnoxActionResult(receipt, approval.CompanyId);
        if (receipt.RequiresReconciliation)
        {
            const string reason = "provider_outcome_requires_reconciliation";
            var message = InternalCompanyToolContract.SupplierBillIntakeReason(reason,
                CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv");
            var failed = ToolExecutionResult.Failed(attempt.ToolName, attempt.ActionType, "reconciliation_required", reason,
                message, new() { ["data"] = new JsonObject { ["result"] = result } });
            attempt.MarkReconciliationRequired(BuildApprovedApprovalPolicyDecision(approval), failed.ToStructuredPayload(), message);
        }
        else
            MarkRecovered(result);
        return true;

        void MarkRecovered(JsonObject result)
        {
            var recovered = ToolExecutionResult.Succeeded(attempt.ToolName, attempt.ActionType,
                new() { ["data"] = new JsonObject { ["result"] = result } });
            attempt.MarkExecuted(BuildApprovedApprovalPolicyDecision(approval), recovered.ToStructuredPayload());
        }
    }

    private static bool MatchesProviderReceipt(JsonObject metadata, Guid approvalId, string action) =>
        metadata[SupplierBillIntakeAgentTools.OriginatingProviderApproval]?.GetValue<string>() == approvalId.ToString("D") &&
        metadata[SupplierBillIntakeAgentTools.ApprovedProviderAction]?.GetValue<string>() == action;
}
