using System.Text.Json.Nodes;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Workflows;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class CompanyAgentToolExecutionService
{
    internal const string ReusedPostingExecutionKey = "reusedPostingExecutionId";
    internal static string SupplierBillPostingBlockedMessage(bool swedish) => swedish
        ? "Bokföringen är blockerad. Förbered och godkänn det aktuella bokföringsunderlaget innan du begär bokföring."
        : "Posting is blocked. Prepare and approve the current accounting entry before requesting posting.";


    private static readonly string[] PostingReviewBindingFields =
    [
        "schemaVersion", "toolVersion", "delegationAuthorityId", "normalizedPayloadHash", "targetSnapshotHash",
        "effectiveAuthorityVersion", "effectiveAuthorityHash", "riskPolicyVersion", "financeApprovalPolicyVersion",
        "thresholdEvaluationHash", "integrationStateHash", "financeAutonomy"
    ];

    private async Task<ExecuteAgentToolResultDto> BlockSupplierBillPostingAsync(ToolExecutionAttempt attempt,
        ToolExecutionDecisionDto decision, CancellationToken cancellationToken)
    {
        var message = SupplierBillPostingBlockedMessage(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv");
        var result = ToolExecutionResult.Failed(attempt.ToolName, attempt.ActionType,
            ToolExecutionStatus.Failed.ToStorageValue(), SupplierBillAccountingReasonCodes.ApprovalRequired, message);
        attempt.MarkFailed(SerializeDecision(decision), result.ToStructuredPayload());
        await _dbContext.SaveChangesAsync(cancellationToken);
        return new(attempt.Id, attempt.Status.ToStorageValue(), null, decision, attempt.ResultPayload, message);
    }

    private async Task<IDistributedLockHandle?> AcquireSupplierBillPostingApprovalLockAsync(
        ToolExecutionAttempt attempt, CancellationToken cancellationToken)
    {
        if (!attempt.ToolName.Equals(SupplierBillAccountingAgentToolIds.PostApproved, StringComparison.OrdinalIgnoreCase) ||
            ReadPayloadGuid(attempt.RequestPayload, "billId") is not Guid billId)
            return null;

        var key = $"supplier-bill-posting-approval:{attempt.CompanyId:N}:{billId:N}";
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var handle = await _approvalLocks.TryAcquireAsync(key, TimeSpan.FromMinutes(5), cancellationToken);
            if (handle is not null)
                return handle;
            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        }
    }

    private async Task<(ApprovalRequest Approval, ToolExecutionAttempt Attempt)?> FindSupplierBillPostingApprovalAsync(
        ToolExecutionAttempt attempt, Guid initiatingUserId, JsonObject binding, CancellationToken cancellationToken)
    {
        var candidates = await (
            from approval in _dbContext.ApprovalRequests.IgnoreQueryFilters().AsNoTracking()
            join original in _dbContext.ToolExecutionAttempts.IgnoreQueryFilters().AsNoTracking()
                on new { approval.CompanyId, Id = approval.ToolExecutionAttemptId } equals new { original.CompanyId, Id = (Guid?)original.Id }
            where approval.CompanyId == attempt.CompanyId && approval.AgentId == attempt.AgentId &&
                approval.RequestedByUserId == initiatingUserId && approval.ToolName == attempt.ToolName &&
                (approval.Status == ApprovalRequestStatus.Pending || approval.Status == ApprovalRequestStatus.Approved) &&
                original.ApprovalRequestId == approval.Id && original.Status == ToolExecutionStatus.AwaitingApproval &&
                original.ActionType == attempt.ActionType && original.Scope == attempt.Scope &&
                original.TaskId == attempt.TaskId && original.WorkflowInstanceId == attempt.WorkflowInstanceId
            orderby approval.Status == ApprovalRequestStatus.Approved descending, approval.CreatedUtc, approval.Id
            select new { Approval = approval, Attempt = original })
            .ToListAsync(cancellationToken);

        var now = DateTime.UtcNow;
        foreach (var candidate in candidates)
        {
            if (candidate.Approval.ThresholdContext.GetValueOrDefault("approvalBinding") is not JsonObject retained ||
                !PostingReviewBindingFields.All(key => JsonNode.DeepEquals(retained[key], binding[key])))
                continue;

            var active = candidate.Approval.Status == ApprovalRequestStatus.Pending
                ? FinanceApprovalContinuationBinding.ReadBindingUtc(retained, "expiresUtc") > now
                : candidate.Attempt.ResultPayload.ContainsKey(ActionApprovalTargetHandler.SupplierBillPostingQueuedKey);
            if (active)
                return (candidate.Approval, candidate.Attempt);
        }
        return null;
    }
}
