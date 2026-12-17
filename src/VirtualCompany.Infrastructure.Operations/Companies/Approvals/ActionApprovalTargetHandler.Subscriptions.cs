using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using static VirtualCompany.Infrastructure.Companies.ApprovalPayloadValues;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class ActionApprovalTargetHandler
{
    private async Task<bool> TryRecoverSupplierSubscriptionWorkflowAsync(ApprovalRequest approval,
        ToolExecutionAttempt attempt, CancellationToken ct)
    {
        if (!SupplierSubscriptionAgentToolIds.Commands.Contains(attempt.ToolName)) return false;
        var confirm = attempt.ToolName == SupplierSubscriptionAgentToolIds.ConfirmBillMatch;
        var action = confirm ? "supplier_subscription.match.manually_confirmed" : "supplier_subscription.receipt_evidence.linked";
        var scope = approval.CompanyId;
        var args = attempt.RequestPayload;
        if (!Guid.TryParse(TryReadString(args, "billId"), out var billId) ||
            !Guid.TryParse(TryReadString(args, "subscriptionId"), out var agreementId))
            return false;
        var target = agreementId.ToString("D");
        var receipts = await _dbContext.AuditEvents.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == scope && item.RelatedApprovalRequestId == approval.Id &&
                item.RelatedToolExecutionAttemptId == attempt.Id && item.Action == action &&
                item.TargetType == "supplier_subscription" && item.TargetId == target)
            .Select(item => item.Metadata).Take(2).ToArrayAsync(ct);
        if (receipts is not [var receipt] ||
            !Guid.TryParse(receipt.GetValueOrDefault("matchId"), out var matchId) ||
            !Guid.TryParse(receipt.GetValueOrDefault("billId"), out var storedBill) || storedBill != billId ||
            !string.Equals(receipt.GetValueOrDefault("reviewedEvidenceHash"), TryReadString(args, "expectedEvidenceHash"), StringComparison.Ordinal))
            return false;
        if (confirm && (!Guid.TryParse(TryReadString(args, "matchId"), out var reviewedMatch) || reviewedMatch != matchId) ||
            !confirm && (!Guid.TryParse(TryReadString(args, "documentId"), out var doc) ||
                !Guid.TryParse(receipt.GetValueOrDefault("documentId"), out var recordedDoc) || doc != recordedDoc))
            return false;

        var match = await _dbContext.SupplierSubscriptionBillMatches.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == scope && item.Id == matchId && item.BillId == billId &&
                item.SubscriptionId == agreementId && item.Bill.CompanyId == scope && item.Subscription.CompanyId == scope)
            .Select(item => new { item.Bill.BillNumber, item.Status, item.ExpectedAmount, item.ActualAmount, item.Bill.Currency })
            .SingleOrDefaultAsync(ct);
        if (match is null) return false;

        var payload = new JsonObject
        {
            ["companyId"] = scope,
            ["billId"] = billId,
            ["subscriptionId"] = agreementId,
            ["status"] = match.Status,
            ["path"] = $"/finance/supplier-bills/{billId:D}?companyId={scope:D}",
            ["agreementPath"] = $"/finance/supplier-subscriptions?companyId={scope:D}&subscriptionId={agreementId:D}",
            ["match"] = new JsonObject { ["id"] = matchId, ["billId"] = billId, ["billNumber"] = match.BillNumber,
                ["status"] = match.Status, ["expectedAmount"] = match.ExpectedAmount, ["actualAmount"] = match.ActualAmount,
                ["currency"] = match.Currency },
            ["items"] = new JsonArray(new JsonObject { ["recordType"] = "bill", ["recordId"] = billId.ToString("D") })
        };
        var recovered = ToolExecutionResult.Succeeded(attempt.ToolName, attempt.ActionType,
            new() { ["data"] = new JsonObject { ["result"] = payload } });
        attempt.MarkExecuted(BuildApprovedApprovalPolicyDecision(approval), recovered.ToStructuredPayload());
        return true;
    }
}
