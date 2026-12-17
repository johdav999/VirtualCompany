using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class FinanceConversationRunProcessor
{
    private async Task<WorkflowResult> ReadMailboxScanAsync(Guid company, JsonObject? result, CancellationToken ct)
    {
        if (WorkflowId(result?["scanId"]) is not Guid scanId)
            return new(FinanceConversationRunStepStatuses.Reconciling);
        var scan = await _db.EmailIngestionRuns.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == company && item.Id == scanId)
            .Select(item => new { item.CompletedUtc, HasFailure = item.FailureDetails != null && item.FailureDetails != "" })
            .SingleOrDefaultAsync(ct);
        if (scan is null) return new(FinanceConversationRunStepStatuses.Reconciling);
        var status = scan.HasFailure ? "failed" : scan.CompletedUtc.HasValue ? "completed" : "running";
        var state = scan.HasFailure ? FinanceConversationRunStepStatuses.Failed : scan.CompletedUtc.HasValue
            ? FinanceConversationRunStepStatuses.Completed : FinanceConversationRunStepStatuses.Queued;
        return new(state, "finance_mailbox_scan", scanId, status, $"/finance/mailbox?companyId={company:D}",
            scan.HasFailure ? "finance_mailbox_scan_failed" : null,
            WorkflowText("Open the Finance mailbox to review the scan failure.", "Öppna ekonomibrevlådan för att granska sökfelet."));
    }

    private async Task<WorkflowResult> ReadSupplierRegistrationAsync(Guid company, IReadOnlyDictionary<string, JsonNode?> arguments,
        JsonObject? result, CancellationToken ct)
    {
        var registration = result?["fortnoxRegistration"] as JsonObject;
        if (WorkflowId(arguments.GetValueOrDefault("inboxItemId")) is not Guid inboxId ||
            WorkflowId(registration?["writeRequestId"]) is not Guid commandId)
            return new(FinanceConversationRunStepStatuses.Reconciling);
        var approvalId = WorkflowId(registration?["approvalId"]);
        var command = await _db.FinanceIntegrationWriteCommands.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == company && item.Id == commandId && item.ApprovalId == approvalId)
            .Select(item => new { item.Status, item.FailureCategory }).SingleOrDefaultAsync(ct);
        if (command is null) return new(FinanceConversationRunStepStatuses.Reconciling);
        var state = command.Status switch
        {
            FinanceIntegrationWriteCommandRecordStatuses.Executed => FinanceConversationRunStepStatuses.Completed,
            FinanceIntegrationWriteCommandRecordStatuses.Approved or FinanceIntegrationWriteCommandRecordStatuses.Executing or
                FinanceIntegrationWriteCommandRecordStatuses.AwaitingApproval => FinanceConversationRunStepStatuses.Queued,
            FinanceIntegrationWriteCommandRecordStatuses.Rejected or FinanceIntegrationWriteCommandRecordStatuses.Expired or
                FinanceIntegrationWriteCommandRecordStatuses.Cancelled => FinanceConversationRunStepStatuses.Blocked,
            _ => FinanceConversationRunStepStatuses.Reconciling
        };
        var path = command.Status == FinanceIntegrationWriteCommandRecordStatuses.AwaitingApproval && approvalId.HasValue
            ? $"/approvals?companyId={company:D}&approvalId={approvalId.Value:D}"
            : $"/finance/bill-inbox/{inboxId:D}?companyId={company:D}";
        return new(state, "supplier_bill_provider_write", commandId, command.Status, path, command.FailureCategory,
            WorkflowText("Open the bill review to see the Fortnox registration outcome.",
                "Öppna fakturagranskningen för att se utfallet av registreringen i Fortnox."));
    }

    private async Task<WorkflowResult> ReadSupplierProviderActionAsync(Guid company, Guid? approvalId,
        IReadOnlyDictionary<string, JsonNode?> arguments, JsonObject? result, CancellationToken ct)
    {
        if (approvalId is not Guid approval || WorkflowId(arguments.GetValueOrDefault("billId")) is not Guid billId ||
            WorkflowId(result?["actionId"]) is not Guid actionId || WorkflowId(result?["billId"]) != billId ||
            WorkflowValue(arguments.GetValueOrDefault("action")) is not { } action ||
            WorkflowValue(result?["action"]) != action || !SupplierBillIntakeAgentTools.IsDraftAction(action))
            return new(FinanceConversationRunStepStatuses.Reconciling);
        var row = action == SupplierBillIntakeAgentTools.AttachSource
            ? await _db.SupplierInvoiceSourceDocumentAttachments.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == company && item.BillId == billId && item.Id == actionId)
                .Select(item => new ProviderActionState(item.Status, item.ProviderMetadata)).SingleOrDefaultAsync(ct)
            : await _db.SupplierInvoiceDraftActions.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == company && item.BillId == billId && item.Id == actionId)
                .Select(item => new ProviderActionState(item.Status, item.ProviderMetadata)).SingleOrDefaultAsync(ct);
        if (row is null || WorkflowId(row.Metadata[SupplierBillIntakeAgentTools.OriginatingProviderApproval]) != approval ||
            WorkflowValue(row.Metadata[SupplierBillIntakeAgentTools.ApprovedProviderAction]) != action)
            return new(FinanceConversationRunStepStatuses.Reconciling);
        var completed = action switch
        {
            SupplierBillIntakeAgentTools.AttachSource => SupplierInvoiceSourceDocumentAttachmentStatuses.Attached,
            SupplierBillIntakeAgentTools.UpdateDraft => SupplierInvoiceDraftActionStatuses.Updated,
            _ => SupplierInvoiceDraftActionStatuses.Booked
        };
        var state = row.Status == completed ? FinanceConversationRunStepStatuses.Completed :
            row.Status is SupplierInvoiceSourceDocumentAttachmentStatuses.AttachmentRequested or
                SupplierInvoiceDraftActionStatuses.BookkeepingRequested or SupplierInvoiceDraftActionStatuses.UpdatePending
                ? FinanceConversationRunStepStatuses.Queued : FinanceConversationRunStepStatuses.Reconciling;
        return new(state, "supplier_bill_provider_action", actionId, row.Status,
            $"/finance/supplier-bills/{billId:D}?companyId={company:D}");
    }

    private sealed record ProviderActionState(string Status, JsonObject Metadata);
}
