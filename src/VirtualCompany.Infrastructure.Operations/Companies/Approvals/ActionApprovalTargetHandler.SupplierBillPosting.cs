using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using static VirtualCompany.Infrastructure.Companies.ApprovalPayloadValues;

namespace VirtualCompany.Infrastructure.Companies;

internal sealed record ApprovedSupplierBillPosting(Guid CompanyId, Guid ApprovalId, Guid AttemptId)
{
    public const string Topic = "company.supplier_bill_accounting.posting_approved";
}

public sealed partial class CompanyApprovalRequestService
{
    internal Task DispatchSupplierBillPostingAsync(ApprovedSupplierBillPosting message, CancellationToken cancellationToken) =>
        ((ActionApprovalTargetHandler)_serviceProvider.GetRequiredKeyedService<IApprovalTargetHandler>(ApprovalTargetEntityType.Action))
            .DispatchSupplierBillPostingAsync(message, cancellationToken);
}

public sealed partial class ActionApprovalTargetHandler
{
    internal const string SupplierBillPostingQueuedKey = "supplierBillPostingQueued";

    private static string QueuedSupplierBillPostingMessage() =>
        System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv"
            ? "Godkänd och köad för bokföring"
            : "Approved and queued for posting";

    internal async Task DispatchSupplierBillPostingAsync(ApprovedSupplierBillPosting message, CancellationToken cancellationToken)
    {
        var approval = await _dbContext.ApprovalRequests.IgnoreQueryFilters().SingleOrDefaultAsync(row =>
            row.CompanyId == message.CompanyId && row.Id == message.ApprovalId &&
            row.TargetEntityType == "action" && row.TargetEntityId == message.AttemptId, cancellationToken)
            ?? throw new CompanyOutboxPermanentException("The supplier bill posting approval is unavailable.");
        var attempt = await _dbContext.ToolExecutionAttempts.IgnoreQueryFilters().SingleOrDefaultAsync(row =>
            row.CompanyId == message.CompanyId && row.Id == message.AttemptId && row.ApprovalRequestId == approval.Id &&
            row.Scope == "finance" && row.ToolName == SupplierBillAccountingAgentToolIds.PostApproved &&
            row.ActionType == ToolActionType.Execute, cancellationToken)
            ?? throw new CompanyOutboxPermanentException("The approved supplier bill posting attempt is unavailable.");

        if (attempt.Status != ToolExecutionStatus.AwaitingApproval)
            return;

        // The journal can commit before the worker records its tool outcome. Recover only the
        // receipt for the exact company, bill and approval-bound version.
        if (approval.CanExecuteGuardedAction && approval.ThresholdContext.GetValueOrDefault("approvalBinding") is JsonObject binding &&
            FinanceApprovalContinuationBinding.HasApprovedSupplierBillPostingTarget(binding) &&
            FinanceApprovalContinuationBinding.ReadBindingString(binding, "normalizedPayloadHash") ==
                FinanceApprovalContinuationBinding.ComputePayloadHash(attempt.RequestPayload) &&
            Guid.TryParse(TryReadString(attempt.RequestPayload, "billId"), out var billId) &&
            attempt.RequestPayload.GetValueOrDefault("expectedVersion") is JsonValue expectedVersion &&
            expectedVersion.TryGetValue<long>(out var version))
        {
            var idempotencyKey = SupplierBillAccountingPostingIdentity.Build(billId, version);
            var voucher = await _dbContext.LedgerEntries.IgnoreQueryFilters().AsNoTracking()
                .Where(entry => entry.CompanyId == message.CompanyId && entry.SourceType == "supplier_bill" &&
                    entry.IdempotencyKey == idempotencyKey && entry.Status == LedgerEntryStatuses.Posted)
                .Select(entry => entry.EntryNumber)
                .SingleOrDefaultAsync(cancellationToken);
            if (voucher is not null)
            {
                var result = ToolExecutionResult.Succeeded(attempt.ToolName, attempt.ActionType,
                    new() { ["data"] = new JsonObject { ["posting"] = new JsonObject { ["voucherNumber"] = voucher } } });
                attempt.MarkExecuted(BuildApprovedApprovalPolicyDecision(approval), result.ToStructuredPayload());
                await _dbContext.SaveChangesAsync(cancellationToken);
                return;
            }
        }

        await ApplyDecisionCoreAsync(approval, cancellationToken, runQueuedSupplierBillPosting: true);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
