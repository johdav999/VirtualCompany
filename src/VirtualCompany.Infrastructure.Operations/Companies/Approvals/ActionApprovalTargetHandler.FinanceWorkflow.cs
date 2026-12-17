using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using static VirtualCompany.Infrastructure.Companies.ApprovalPayloadValues;

namespace VirtualCompany.Infrastructure.Companies;

internal sealed record ApprovedFinanceWorkflowCommand(Guid CompanyId, Guid ApprovalId, Guid AttemptId)
{
    public const string Topic = "company.finance.workflow_command_approved";
}

public sealed partial class CompanyApprovalRequestService
{
    internal Task DispatchFinanceWorkflowAsync(ApprovedFinanceWorkflowCommand message, CancellationToken cancellationToken) =>
        ((ActionApprovalTargetHandler)_serviceProvider.GetRequiredKeyedService<IApprovalTargetHandler>(ApprovalTargetEntityType.Action))
            .DispatchFinanceWorkflowAsync(message, cancellationToken);
}

public sealed partial class ActionApprovalTargetHandler
{
    internal const string FinanceWorkflowQueuedKey = "financeWorkflowQueued";

    private static bool IsDeferredFinanceWorkflow(string toolName) =>
        FinanceCashOverviewAgentToolIds.FollowUpCommands.Contains(toolName) ||
        FinanceIssueAgentToolIds.Commands.Contains(toolName) ||
        FinancePaymentsAgentTools.Commands.Contains(toolName) ||
        FinanceTransactionsAgentToolIds.Commands.Contains(toolName) ||
        SupplierSubscriptionAgentToolIds.Commands.Contains(toolName) ||
        CustomerInvoiceWorkflowAgentTools.Commands.Contains(toolName) ||
        ReportAgentToolIds.ScheduleWrites.Contains(toolName) ||
        toolName is SupplierBillIntakeAgentTools.ScanMailbox or SupplierBillIntakeAgentTools.ApplyBusinessReview or
            SupplierBillIntakeAgentTools.RequestFortnoxRegistration or SupplierBillIntakeAgentTools.ApplyFortnoxDraftAction or
            SupplierBillIntakeAgentTools.LinkSourcePdf ||
        toolName is SupplierBillAccountingAgentToolIds.SubmitAccounting or SupplierBillAccountingAgentToolIds.RequestPaymentProposal or
            ReportAgentToolIds.Generate;

    internal async Task DispatchFinanceWorkflowAsync(ApprovedFinanceWorkflowCommand message, CancellationToken cancellationToken)
    {
        var approval = await _dbContext.ApprovalRequests.IgnoreQueryFilters().SingleOrDefaultAsync(row =>
            row.CompanyId == message.CompanyId && row.Id == message.ApprovalId &&
            row.TargetEntityType == "action" && row.TargetEntityId == message.AttemptId, cancellationToken)
            ?? throw new CompanyOutboxPermanentException("The Finance workflow approval is unavailable.");
        var attempt = await _dbContext.ToolExecutionAttempts.IgnoreQueryFilters().SingleOrDefaultAsync(row =>
            row.CompanyId == message.CompanyId && row.Id == message.AttemptId &&
            row.ApprovalRequestId == approval.Id && row.Scope == "finance" && row.ActionType == ToolActionType.Execute,
            cancellationToken) ?? throw new CompanyOutboxPermanentException("The Finance workflow attempt is unavailable.");
        if (!IsDeferredFinanceWorkflow(attempt.ToolName))
            throw new CompanyOutboxPermanentException("The approved Finance workflow tool is unavailable.");
        if (attempt.Status != ToolExecutionStatus.AwaitingApproval)
            return;

        // An owning transaction can finish before the worker records its outcome.
        if (approval.CanExecuteGuardedAction && approval.ThresholdContext.GetValueOrDefault("approvalBinding") is JsonObject binding &&
            FinanceApprovalContinuationBinding.ReadBindingString(binding, "normalizedPayloadHash") ==
                FinanceApprovalContinuationBinding.ComputePayloadHash(attempt.RequestPayload) &&
            (await TryRecoverCustomerInvoiceWorkflowAsync(approval, attempt, cancellationToken) ||
             await TryRecoverCustomerReceivablesWorkflowAsync(approval, attempt, cancellationToken) ||
             await TryRecoverSupplierBillWorkflowAsync(approval, attempt, cancellationToken) ||
             await TryRecoverSupplierBillIntakeAsync(approval, attempt, cancellationToken) ||
             await TryRecoverSupplierSubscriptionWorkflowAsync(approval, attempt, cancellationToken)))
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        await ApplyDecisionCoreAsync(approval, cancellationToken, runQueuedFinanceWorkflow: true);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<bool> TryRecoverCustomerInvoiceWorkflowAsync(ApprovalRequest approval,
        ToolExecutionAttempt attempt, CancellationToken ct)
    {
        var action = attempt.ToolName switch
        {
            CustomerInvoiceWorkflowAgentTools.SubmitDraft => "submit",
            CustomerInvoiceWorkflowAgentTools.IssueDraft => "issue",
            _ => null
        };
        if (action is null || !Guid.TryParse(TryReadString(attempt.RequestPayload, "draftId"), out var draftId))
            return false;
        var key = FinanceApprovalContinuationBinding.BuildCustomerInvoiceWorkflowKey(attempt.RequestPayload);
        var receipt = await _dbContext.CustomerInvoiceDraftOperations.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == approval.CompanyId && item.DraftId == draftId &&
                item.Action == action && item.IdempotencyKey == key)
            .Select(item => new
            {
                item.ApprovalRequestId, item.ResultVersion, item.Draft.Status,
                item.Draft.IssuedInvoiceId, item.Draft.IssuedLedgerEntryId, item.Draft.IssuedSnapshotHash
            }).SingleOrDefaultAsync(ct);
        if (receipt is null) return false;

        JsonObject result;
        if (action == "issue" && receipt is { IssuedInvoiceId: Guid invoiceId, IssuedLedgerEntryId: Guid voucherId })
        {
            var number = await _dbContext.FinanceInvoices.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == approval.CompanyId && item.Id == invoiceId)
                .Select(item => item.InvoiceNumber).SingleOrDefaultAsync(ct);
            if (string.IsNullOrEmpty(number)) return false;
            result = new()
            {
                ["issue"] = new JsonObject { ["invoiceId"] = invoiceId, ["ledgerEntryId"] = voucherId,
                    ["documentNumber"] = number, ["snapshotHash"] = receipt.IssuedSnapshotHash },
                ["path"] = $"/finance/invoices/{invoiceId:D}?companyId={approval.CompanyId:D}",
                ["items"] = new JsonArray(new JsonObject { ["recordType"] = "invoice", ["recordId"] = invoiceId.ToString("D") })
            };
        }
        else if (action == "submit" && receipt.ApprovalRequestId is Guid owningApproval)
        {
            result = new()
            {
                ["submission"] = new JsonObject
                {
                    ["approvalRequestId"] = owningApproval,
                    ["draft"] = new JsonObject { ["id"] = draftId, ["version"] = receipt.ResultVersion,
                        ["resultHash"] = TryReadString(attempt.RequestPayload, "expectedResultHash"), ["status"] = receipt.Status }
                },
                ["path"] = $"/approvals?companyId={approval.CompanyId:D}&approvalId={owningApproval:D}",
                ["items"] = new JsonArray(new JsonObject { ["recordType"] = "customer_invoice_draft", ["recordId"] = draftId.ToString("D") })
            };
        }
        else return false;

        var recovered = ToolExecutionResult.Succeeded(attempt.ToolName, attempt.ActionType,
            new() { ["data"] = new JsonObject { ["result"] = result } });
        attempt.MarkExecuted(BuildApprovedApprovalPolicyDecision(approval), recovered.ToStructuredPayload());
        return true;
    }

    internal static string ApprovedQueuedFinanceWorkflowMessage(bool swedish) =>
        swedish ? "Godkänd och köad för verkställighet" : "Approved and queued for execution";
}
