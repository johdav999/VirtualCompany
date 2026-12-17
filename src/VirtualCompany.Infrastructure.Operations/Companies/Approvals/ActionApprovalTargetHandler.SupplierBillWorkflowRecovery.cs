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
    private async Task<bool> TryRecoverSupplierBillWorkflowAsync(
        ApprovalRequest approval, ToolExecutionAttempt attempt, CancellationToken cancellationToken)
    {
        if (attempt.ToolName != SupplierBillAccountingAgentToolIds.SubmitAccounting ||
            !Guid.TryParse(TryReadString(attempt.RequestPayload, "billId"), out var billId) ||
            !long.TryParse(TryReadString(attempt.RequestPayload, "expectedVersion"), NumberStyles.None,
                CultureInfo.InvariantCulture, out var expectedVersion) ||
            TryReadString(attempt.RequestPayload, "expectedPreviewHash") is not { } expectedHash)
            return false;

        var profile = await _dbContext.SupplierBillAccountingProfiles.IgnoreQueryFilters().AsNoTracking()
            .Include(item => item.ApprovalRequest)
            .SingleOrDefaultAsync(item => item.CompanyId == approval.CompanyId && item.BillId == billId, cancellationToken);
        if (profile?.ApprovalRequest is not { } owningApproval ||
            (profile.Version != expectedVersion && profile.Version - 1 != expectedVersion) ||
            !string.Equals(profile.PayloadHash, expectedHash, StringComparison.Ordinal) ||
            string.IsNullOrEmpty(profile.SourceDocumentHash) ||
            owningApproval.CompanyId != approval.CompanyId || owningApproval.TargetEntityId != profile.Id ||
            owningApproval.TargetEntityType != ApprovalTargetEntityType.SupplierBillAccounting.ToStorageValue())
            return false;

        var facts = owningApproval.ThresholdContext;
        var expectedIdempotencyKey = FormattableString.Invariant($"supplier-bill-submit:{billId:N}:v{expectedVersion}:{expectedHash}");
        if (!Guid.TryParse(TryReadString(facts, SupplierBillAccountingApprovalEvidence.OriginatingAgentApprovalId), out var origin) ||
            origin != approval.Id ||
            !Guid.TryParse(TryReadString(facts, "billId"), out var reviewedBillId) || reviewedBillId != billId ||
            TryReadString(facts, "sourceVersion") != profile.Version.ToString(CultureInfo.InvariantCulture) ||
            TryReadString(facts, "payloadHash") != expectedHash ||
            TryReadString(facts, "sourceDocumentHash") != profile.SourceDocumentHash ||
            TryReadString(facts, "idempotencyKey") != expectedIdempotencyKey)
            return false;

        var result = new JsonObject
        {
            ["status"] = profile.Status == SupplierBillAccountingStatuses.AwaitingApproval &&
                owningApproval.Status == ApprovalRequestStatus.Approved
                    ? SupplierBillAccountingStatuses.ReadyToPost
                    : profile.Status,
            ["version"] = profile.Version,
            ["approvalId"] = owningApproval.Id,
            ["approvalStatus"] = owningApproval.Status.ToStorageValue(),
            ["approvalPath"] = $"/approvals?companyId={approval.CompanyId:D}&approvalId={owningApproval.Id:D}",
            ["reusedApproval"] = true,
            ["items"] = new JsonArray(new JsonObject { ["recordType"] = "bill", ["recordId"] = billId.ToString("D") })
        };
        var recovered = ToolExecutionResult.Succeeded(attempt.ToolName, attempt.ActionType,
            new() { ["data"] = new JsonObject { ["result"] = result } });
        attempt.MarkExecuted(BuildApprovedApprovalPolicyDecision(approval), recovered.ToStructuredPayload());
        return true;
    }
}
