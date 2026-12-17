using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using ActorKinds = VirtualCompany.Application.Finance.SupplierBillCompletionActorKinds;
using ProgressKeys = VirtualCompany.Application.Finance.SupplierBillProgressKeys;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class CompanyFinanceReadService
{
    private async Task<IReadOnlyDictionary<string, SupplierBillCompletionActorDto>> LoadSupplierBillCompletionActorsAsync(
        Guid companyId,
        FinanceBillRow bill,
        SupplierInvoicePaymentProposalDto? paymentProposal,
        SupplierInvoiceDraftActionDto? draftAction,
        bool hasFortnoxReference,
        bool isFullyPaid,
        CancellationToken cancellationToken)
    {
        var virtualCompany = new SupplierBillCompletionActorDto(ActorKinds.System, "Virtual Company");
        var fortnox = new SupplierBillCompletionActorDto(ActorKinds.System, "Fortnox");
        var actors = new Dictionary<string, SupplierBillCompletionActorDto>();
        var users = new Dictionary<string, Guid>();
        var agents = new Dictionary<string, Guid>();
        var agentApprovals = new Dictionary<string, Guid>();

        void SetUser(string step, Guid? id)
        {
            if (id is Guid userId && userId != Guid.Empty)
                users[step] = userId;
        }

        var sourceSystem = bill.ProviderKey switch
        {
            FinanceIntegrationProviderKeys.Fortnox => fortnox,
            FinanceDataSources.Spiris => new SupplierBillCompletionActorDto(ActorKinds.System, "Spiris"),
            _ when bill.SourceType == FinanceRecordSourceTypes.Fortnox => fortnox,
            _ => null
        };
        if (sourceSystem is not null)
            actors[ProgressKeys.Received] = sourceSystem;
        else if (bill.SourceDetectedBillId.HasValue || bill.SourceType == FinanceRecordSourceTypes.Simulation)
            actors[ProgressKeys.Received] = virtualCompany;

        // These steps are validations of the current invoice data in the flow.
        if (bill.Amount != 0m && bill.DueUtc != default && !string.IsNullOrWhiteSpace(bill.BillNumber))
            actors[ProgressKeys.Checked] = virtualCompany;
        if (bill.CounterpartyId != Guid.Empty && !string.IsNullOrWhiteSpace(bill.CounterpartyName))
            actors[ProgressKeys.Supplier] = virtualCompany;

        if (bill.SourceDetectedBillId is Guid detectedBillId)
        {
            var review = await _dbContext.FinanceBillReviewActions.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.DetectedBillId == detectedBillId &&
                    x.Action == "approve" && x.NewStatus == FinanceBillInboxStatuses.Approved)
                .OrderByDescending(x => x.OccurredUtc).ThenByDescending(x => x.Id)
                .Select(x => new { x.Id, x.ActorDisplayName })
                .FirstOrDefaultAsync(cancellationToken);
            if (review is not null)
            {
                actors[ProgressKeys.BillApproval] = new(ActorKinds.User, review.ActorDisplayName);
                // Agent continuations retain the originating approval as the review action ID.
                agentApprovals[ProgressKeys.BillApproval] = review.Id;
            }
        }

        if (hasFortnoxReference || sourceSystem == fortnox ||
            draftAction?.Status is SupplierInvoiceDraftActionStatuses.Updated or SupplierInvoiceDraftActionStatuses.Booked)
            actors[ProgressKeys.Fortnox] = fortnox;

        var accounting = await _dbContext.SupplierBillAccountingProfiles.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.BillId == bill.Id)
            .Select(x => new { x.ApprovalRequestId, x.LedgerEntryId })
            .SingleOrDefaultAsync(cancellationToken);
        if (accounting?.ApprovalRequestId is Guid approvalId)
        {
            var approval = await _dbContext.ApprovalRequests.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.Id == approvalId)
                .Select(x => new
                {
                    x.RequestedByUserId,
                    x.ThresholdContext,
                    ApprovedBy = x.Steps.Where(step => step.Status == ApprovalStepStatus.Approved)
                        .OrderByDescending(step => step.SequenceNo).Select(step => step.DecidedByUserId).FirstOrDefault()
                })
                .SingleOrDefaultAsync(cancellationToken);
            if (approval is not null)
            {
                SetUser(ProgressKeys.AccountingPreparation, approval.RequestedByUserId);
                SetUser(ProgressKeys.AccountingApproval, approval.ApprovedBy);
                if (approval.ThresholdContext.GetValueOrDefault(SupplierBillAccountingApprovalEvidence.OriginatingAgentApprovalId) is JsonValue value &&
                    value.TryGetValue<string>(out var origin) && Guid.TryParse(origin, out var agentApprovalId))
                    agentApprovals[ProgressKeys.AccountingPreparation] = agentApprovalId;
            }
        }

        if (accounting?.LedgerEntryId is Guid journalId)
            await AddJournalActorAsync(ProgressKeys.LedgerPosting, journalId);

        if (paymentProposal is not null)
        {
            SetUser(ProgressKeys.PaymentApproval, paymentProposal.DecidedByUserId);
            if (paymentProposal.ExportStatus == SupplierInvoicePaymentExportStatuses.Exported)
            {
                switch (paymentProposal.ExportProviderKey)
                {
                    case FinanceIntegrationProviderKeys.Fortnox:
                        actors[ProgressKeys.PaymentRegistration] = fortnox;
                        break;
                    case FinanceDataSources.Spiris:
                        actors[ProgressKeys.PaymentRegistration] = new(ActorKinds.System, "Spiris");
                        break;
                }
            }
        }

        if (isFullyPaid || bill.SettlementStatus == FinanceSettlementStatuses.Paid)
        {
            var settlementJournalId = await _dbContext.PaymentAllocations.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.BillId == bill.Id && x.ReversalLedgerEntryId == null &&
                    x.SettlementLedgerEntryId != null && x.DocumentOutstandingAfter == 0m)
                .OrderByDescending(x => x.CreatedUtc).ThenByDescending(x => x.Id)
                .Select(x => x.SettlementLedgerEntryId)
                .FirstOrDefaultAsync(cancellationToken);
            if (settlementJournalId is Guid settledJournalId)
                await AddJournalActorAsync(ProgressKeys.Settled, settledJournalId);
        }

        if (users.Count > 0)
        {
            var userIds = users.Values.Distinct().ToArray();
            var names = await _dbContext.Users.AsNoTracking()
                .Where(x => userIds.Contains(x.Id) && x.Memberships.Any(membership => membership.CompanyId == companyId))
                .ToDictionaryAsync(x => x.Id, x => x.DisplayName, cancellationToken);
            foreach (var (step, id) in users)
                actors[step] = new(ActorKinds.User, names.GetValueOrDefault(id));
        }

        if (agentApprovals.Count > 0)
        {
            var approvalIds = agentApprovals.Values.Distinct().ToArray();
            var executions = await (
                from approval in _dbContext.ApprovalRequests.IgnoreQueryFilters().AsNoTracking()
                where approval.CompanyId == companyId && approvalIds.Contains(approval.Id)
                join attempt in _dbContext.ToolExecutionAttempts.IgnoreQueryFilters().AsNoTracking()
                    on new { approval.CompanyId, Id = approval.ToolExecutionAttemptId }
                    equals new { attempt.CompanyId, Id = (Guid?)attempt.Id }
                where attempt.Status == ToolExecutionStatus.Executed
                select new { approval.Id, attempt.AgentId, attempt.ToolName }).ToDictionaryAsync(x => x.Id, cancellationToken);
            foreach (var (step, id) in agentApprovals)
            {
                var completingTool = step == ProgressKeys.BillApproval
                    ? SupplierBillIntakeAgentTools.ApplyBusinessReview
                    : SupplierBillAccountingAgentToolIds.SubmitAccounting;
                if (executions.TryGetValue(id, out var execution) && execution.ToolName == completingTool)
                    agents[step] = execution.AgentId;
            }
        }

        if (agents.Count > 0)
        {
            var agentIds = agents.Values.Distinct().ToArray();
            var names = await _dbContext.Agents.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && agentIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.DisplayName, cancellationToken);
            foreach (var (step, id) in agents)
                actors[step] = new(ActorKinds.Agent, names.GetValueOrDefault(id));
        }

        return actors;

        async Task AddJournalActorAsync(string step, Guid id)
        {
            var targetId = id.ToString("N");
            var posted = await _dbContext.AuditEvents.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.TargetId == targetId &&
                    x.TargetType == AuditTargetTypes.AccountingJournal &&
                    x.Action == AuditEventActions.AccountingJournalPosted && x.Outcome == AuditEventOutcomes.Succeeded)
                .OrderBy(x => x.OccurredUtc).ThenBy(x => x.Id)
                .Select(x => new { x.ActorType, x.ActorId, x.Metadata, x.CorrelationId, x.OccurredUtc })
                .FirstOrDefaultAsync(cancellationToken);
            if (posted is not null && Guid.TryParse(posted.Metadata.GetValueOrDefault("executingAgentId"), out var agentId))
            {
                agents[step] = agentId;
                return;
            }

            // Older journal records can be attributed when the execution and its returned voucher both match.
            if (step == ProgressKeys.LedgerPosting && posted?.CorrelationId is { } correlationId &&
                posted.Metadata.GetValueOrDefault("entryNumber") is { } entryNumber)
            {
                var attempts = await _dbContext.ToolExecutionAttempts.IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.CompanyId == companyId && x.CorrelationId == correlationId &&
                        x.ToolName == SupplierBillAccountingAgentToolIds.PostApproved && x.Status == ToolExecutionStatus.Executed &&
                        x.StartedUtc <= posted.OccurredUtc && x.CompletedUtc >= posted.OccurredUtc)
                    .Select(x => new { x.AgentId, x.ResultPayload })
                    .ToListAsync(cancellationToken);
                var matchingAgents = attempts.Where(x => x.ResultPayload.GetValueOrDefault("data") is JsonObject data &&
                        data["posting"] is JsonObject posting && posting["voucherNumber"] is JsonValue voucher &&
                        voucher.TryGetValue<string>(out var number) && number == entryNumber)
                    .Select(x => x.AgentId).Distinct().Take(2).ToArray();
                if (matchingAgents.Length == 1)
                {
                    agents[step] = matchingAgents[0];
                    return;
                }
            }

            if (posted?.ActorType == AuditActorTypes.System)
                actors[step] = virtualCompany;
            else
                SetUser(step, posted?.ActorId ?? await _dbContext.LedgerEntries.IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.CompanyId == companyId && x.Id == id)
                    .Select(x => x.PostedByUserId).SingleOrDefaultAsync(cancellationToken));
        }
    }
}
