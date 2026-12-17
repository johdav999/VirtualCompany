using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using static VirtualCompany.Infrastructure.Companies.FinanceApprovalContinuationBinding;

namespace VirtualCompany.Infrastructure.Companies;

internal sealed class SupplierBillPostingApprovalQuery(VirtualCompanyDbContext db) : ISupplierBillPostingApprovalQuery
{
    public async Task<SupplierBillPostingApprovalDto?> GetAsync(GetSupplierBillPostingApprovalQuery query, CancellationToken cancellationToken)
    {
        if (query.ApprovalId is null && query.CurrentVersion is not > 0)
            return null;

        var candidates =
            from approval in db.ApprovalRequests.AsNoTracking()
            join attempt in db.ToolExecutionAttempts.AsNoTracking()
                on new { approval.CompanyId, Id = approval.TargetEntityId } equals new { attempt.CompanyId, attempt.Id }
            where approval.CompanyId == query.CompanyId && approval.TargetEntityType == "action" &&
                approval.ToolName == SupplierBillAccountingAgentToolIds.PostApproved &&
                attempt.ToolName == SupplierBillAccountingAgentToolIds.PostApproved &&
                attempt.ActionType == ToolActionType.Execute && attempt.Scope == "finance" &&
                attempt.ApprovalRequestId == approval.Id
            select new { Approval = approval, Attempt = attempt };

        candidates = query.ApprovalId is Guid approvalId
            ? candidates.Where(candidate => candidate.Approval.Id == approvalId)
            : candidates.Where(candidate => candidate.Attempt.Status == ToolExecutionStatus.AwaitingApproval &&
                (candidate.Approval.Status == ApprovalRequestStatus.Pending || candidate.Approval.Status == ApprovalRequestStatus.Approved));

        var now = DateTime.UtcNow;
        await foreach (var candidate in candidates.OrderByDescending(row => row.Approval.Status == ApprovalRequestStatus.Approved)
                           .ThenBy(row => row.Approval.CreatedUtc).ThenBy(row => row.Approval.Id)
                           .AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            if (ReadBoundBillId(candidate.Approval, candidate.Attempt) != query.BillId)
                continue;

            var binding = (JsonObject)candidate.Approval.ThresholdContext["approvalBinding"]!;
            var isCurrent = HasApprovedSupplierBillPostingTarget(binding) &&
                candidate.Attempt.Status == ToolExecutionStatus.AwaitingApproval &&
                candidate.Attempt.RequestPayload.GetValueOrDefault("expectedVersion") is JsonValue version &&
                version.TryGetValue<long>(out var requestedVersion) && requestedVersion == query.CurrentVersion &&
                (candidate.Approval.Status == ApprovalRequestStatus.Pending
                    ? ReadBindingUtc(binding, "expiresUtc") > now
                    : candidate.Approval.Status == ApprovalRequestStatus.Approved &&
                      candidate.Attempt.ResultPayload.ContainsKey(ActionApprovalTargetHandler.SupplierBillPostingQueuedKey));
            if (query.ApprovalId is null && !isCurrent)
                continue;

            return new(candidate.Approval.Id, candidate.Approval.Status.ToStorageValue(), isCurrent);
        }

        return null;
    }

    internal static Guid? ReadBoundBillId(ApprovalRequest approval, ToolExecutionAttempt attempt)
    {
        if (approval.CompanyId != attempt.CompanyId || approval.TargetEntityType != "action" ||
            approval.TargetEntityId != attempt.Id || attempt.ApprovalRequestId != approval.Id ||
            attempt is not { ToolName: SupplierBillAccountingAgentToolIds.PostApproved, Scope: "finance", ActionType: ToolActionType.Execute } ||
            !Guid.TryParse(attempt.RequestPayload.GetValueOrDefault("billId")?.ToString(), out var billId) || billId == Guid.Empty ||
            approval.ThresholdContext.GetValueOrDefault("approvalBinding") is not JsonObject binding ||
            binding["targetSnapshot"] is not JsonArray { Count: 1 } targets ||
            targets[0] is not JsonObject target || ReadBindingString(target, "entityType") != "supplier_bill_accounting" ||
            ReadBindingGuid(binding, "companyId") != approval.CompanyId ||
            ReadBindingGuid(binding, "approvalRequestId") != approval.Id ||
            ReadBindingGuid(binding, "executionId") != attempt.Id ||
            ReadBindingGuid(target, "entityId") != billId ||
            ReadBindingString(binding, "normalizedPayloadHash") != ComputePayloadHash(attempt.RequestPayload))
            return null;

        return billId;
    }
}
