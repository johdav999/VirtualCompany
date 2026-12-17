using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Domain.Entities;
using static VirtualCompany.Application.Finance.CustomerInvoiceWorkflowAgentTools;
using static VirtualCompany.Infrastructure.Companies.ApprovalPayloadValues;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class ActionApprovalTargetHandler
{
    private async Task<bool> TryRecoverCustomerReceivablesWorkflowAsync(
        ApprovalRequest approval, ToolExecutionAttempt attempt, CancellationToken ct)
    {
        var company = approval.CompanyId;
        var payload = attempt.RequestPayload;
        var key = FinanceApprovalContinuationBinding.BuildCustomerInvoiceWorkflowKey(payload);
        Guid? Id(string name) => Guid.TryParse(TryReadString(payload, name), out var id) ? id : null;
        var invoiceId = Id("invoiceId");
        var recordType = "invoice";
        string? path = null;
        var result = new JsonObject();
        switch (attempt.ToolName)
        {
            case ManageSchedule:
            {
                var scheduleId = Id("scheduleId");
                var action = TryReadString(payload, "action");
                var receipt = await _dbContext.CustomerInvoiceScheduleOperations.IgnoreQueryFilters().AsNoTracking()
                    .Where(item => item.CompanyId == company && item.ScheduleId == scheduleId &&
                        item.Action == action && item.IdempotencyKey == key)
                    .Select(item => new { item.ScheduleId, item.ResultVersion, item.Schedule.Status, item.Schedule.ApprovalRequestId })
                    .SingleOrDefaultAsync(ct);
                if (receipt is null) return false;
                var schedule = new JsonObject { ["id"] = receipt.ScheduleId, ["version"] = receipt.ResultVersion, ["status"] = receipt.Status };
                result["schedule"] = schedule;
                if (action == "submit" && receipt.ApprovalRequestId is Guid owningApproval)
                {
                    result["submission"] = new JsonObject { ["approvalRequestId"] = owningApproval, ["schedule"] = schedule.DeepClone() };
                    path = $"/approvals?companyId={company:D}&approvalId={owningApproval:D}";
                }
                path ??= $"/finance/receivables?companyId={company:D}&view=recurring&scheduleId={receipt.ScheduleId:D}";
                invoiceId = receipt.ScheduleId;
                recordType = "customer_invoice_schedule";
                break;
            }
            case SendReminder:
            {
                var reminderId = Id("reminderDraftId");
                var draftBelongsToInvoice = await _dbContext.CustomerReminderDrafts.IgnoreQueryFilters().AsNoTracking()
                    .AnyAsync(item => item.CompanyId == company && item.Id == reminderId && item.InvoiceId == invoiceId, ct);
                if (!draftBelongsToInvoice) return false;
                var delivery = await _dbContext.CustomerReminderDeliveries.IgnoreQueryFilters().AsNoTracking()
                    .Where(item => item.CompanyId == company && item.ReminderDraftId == reminderId && item.IdempotencyKey == key)
                    .Select(item => new { item.Id, item.ReminderDraftId, item.Status, item.AcceptedUtc, item.FailureCode })
                    .SingleOrDefaultAsync(ct);
                if (delivery is null) return false;
                result["delivery"] = new JsonObject
                {
                    ["id"] = delivery.Id, ["reminderDraftId"] = delivery.ReminderDraftId, ["status"] = delivery.Status,
                    ["acceptedUtc"] = delivery.AcceptedUtc, ["failureCode"] = delivery.FailureCode
                };
                break;
            }
            case UpdateCollectionCase:
            {
                var collection = await (from action in _dbContext.CustomerCollectionActions.IgnoreQueryFilters().AsNoTracking()
                    join collectionCase in _dbContext.CustomerCollectionCases.IgnoreQueryFilters().AsNoTracking()
                        on action.CaseId equals collectionCase.Id
                    where action.CompanyId == company && action.IdempotencyKey == key &&
                        collectionCase.CompanyId == company && collectionCase.InvoiceId == invoiceId
                    select new { collectionCase.Id, collectionCase.Version, collectionCase.Status, collectionCase.IsOnHold })
                    .SingleOrDefaultAsync(ct);
                if (collection is null) return false;
                result["case"] = new JsonObject
                {
                    ["id"] = collection.Id, ["version"] = collection.Version, ["status"] = collection.Status, ["isOnHold"] = collection.IsOnHold
                };
                break;
            }
            case ApplyAllocation:
            {
                var paymentId = Id("paymentId");
                var allocation = await _dbContext.PaymentAllocations.IgnoreQueryFilters().AsNoTracking()
                    .Where(item => item.CompanyId == company && item.InvoiceId == invoiceId &&
                        item.PaymentId == paymentId && item.IdempotencyKey == key)
                    .Select(item => new { item.Id, item.PaymentId, item.AllocatedAmount, item.Currency, item.SettlementStatus })
                    .SingleOrDefaultAsync(ct);
                if (allocation is null) return false;
                result["allocation"] = new JsonObject
                {
                    ["id"] = allocation.Id, ["paymentId"] = allocation.PaymentId, ["invoiceId"] = invoiceId,
                    ["allocatedAmount"] = allocation.AllocatedAmount, ["currency"] = allocation.Currency,
                    ["settlementStatus"] = allocation.SettlementStatus
                };
                break;
            }
            case ExecuteCorrection:
            {
                var correctionId = Id("correctionId");
                if (correctionId is not Guid id) return false;
                var target = id.ToString("N");
                var receipt = await _dbContext.AuditEvents.IgnoreQueryFilters().AsNoTracking()
                    .AnyAsync(item => item.CompanyId == company &&
                        item.Action == AuditEventActions.AccountingCustomerInvoiceCorrectionExecuted &&
                        item.TargetType == AuditTargetTypes.CustomerInvoiceCorrection && item.TargetId == target &&
                        item.RelatedToolExecutionAttemptId == attempt.Id, ct);
                if (!receipt) return false;
                var correction = await _dbContext.CustomerInvoiceCorrections.IgnoreQueryFilters().AsNoTracking()
                    .Where(item => item.CompanyId == company && item.Id == id && item.Status == CustomerInvoiceCorrectionStatuses.Executed)
                    .Select(item => new { item.Id, item.InvoiceId, item.Status, item.Version, item.CorrectingInvoiceId, item.LedgerEntryId })
                    .SingleOrDefaultAsync(ct);
                if (correction is null) return false;
                invoiceId = correction.InvoiceId;
                result["correction"] = new JsonObject
                {
                    ["id"] = correction.Id, ["invoiceId"] = correction.InvoiceId, ["status"] = correction.Status,
                    ["version"] = correction.Version, ["correctingInvoiceId"] = correction.CorrectingInvoiceId,
                    ["ledgerEntryId"] = correction.LedgerEntryId
                };
                break;
            }
            default:
                return false;
        }

        if (invoiceId is not Guid recordId) return false;
        result["path"] = path ?? $"/finance/invoices/{recordId:D}?companyId={company:D}";
        result["items"] = new JsonArray(new JsonObject { ["recordType"] = recordType, ["recordId"] = recordId.ToString("D") });
        var recovered = ToolExecutionResult.Succeeded(attempt.ToolName, attempt.ActionType,
            new() { ["data"] = new JsonObject { ["result"] = result } });
        attempt.MarkExecuted(BuildApprovedApprovalPolicyDecision(approval), recovered.ToStructuredPayload());
        return true;
    }
}
