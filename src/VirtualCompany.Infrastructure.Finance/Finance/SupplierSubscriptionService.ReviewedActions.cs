using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class SupplierSubscriptionService
{
    public async Task<IReadOnlyList<SupplierSubscriptionReviewedAction>> ReadReviewedActionsAsync(
        GetSupplierSubscriptionReviewedActionsQuery query, CancellationToken ct)
    {
        var member = await FindReviewerAsync(query.CompanyId, query.ActorUserId, ct);
        if (member is null) return [];
        var bill = await LoadBillForReadAsync(query.CompanyId, query.BillId, ct);
        if (bill is null || !IsMatchableBill(bill)) return [];
        var candidates = await _dbContext.SupplierSubscriptionBillMatches.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == query.CompanyId && item.BillId == bill.Id &&
                (!query.SubscriptionId.HasValue || item.SubscriptionId == query.SubscriptionId) &&
                item.Status != SupplierSubscriptionMatchStatuses.Rejected)
            .OrderBy(item => item.Id).Take(20)
            .Select(item => new { item.SubscriptionId, item.Id }).ToArrayAsync(ct);
        var results = new List<SupplierSubscriptionReviewedAction>();
        foreach (var candidate in candidates)
        {
            var review = await ReadActionAsync(query.CompanyId, bill, candidate.SubscriptionId, candidate.Id, null, member, query.AgentId, ct);
            if (review is not null) results.Add(review);
        }
        if (query.SubscriptionId is Guid agreement && bill.DocumentId is Guid document)
        {
            var review = await ReadActionAsync(query.CompanyId, bill, agreement, null, document, member, query.AgentId, ct);
            if (review is not null) results.Add(review);
        }
        return results;
    }

    public async Task<SupplierBillSubscriptionContextDto> ApplyReviewedActionAsync(
        ApplyReviewedSupplierSubscriptionActionCommand command, CancellationToken ct)
    {
        if (command.MatchId.HasValue == command.DocumentId.HasValue || command.ApprovalRequestId == Guid.Empty ||
            command.ActorUserId == Guid.Empty || command.ToolExecutionAttemptId == Guid.Empty)
            throw ReviewError("finance_subscription_review_required");

        if (!_dbContext.Database.IsRelational() || _dbContext.Database.CurrentTransaction is not null)
            return await ApplyReviewedWithinTransactionAsync(command, ct);

        var strategy = _dbContext.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var result = await ApplyReviewedWithinTransactionAsync(command, ct);
            await transaction.CommitAsync(ct);
            return result;
        });
    }

    private async Task<SupplierBillSubscriptionContextDto> ApplyReviewedWithinTransactionAsync(
        ApplyReviewedSupplierSubscriptionActionCommand command, CancellationToken ct)
    {
        var company = command.CompanyId;
        var action = command.MatchId.HasValue ? SupplierSubscriptionAgentToolIds.ConfirmBillMatch : SupplierSubscriptionAgentToolIds.LinkReceipt;
        var auditAction = command.MatchId.HasValue ? "supplier_subscription.match.manually_confirmed" : "supplier_subscription.receipt_evidence.linked";
        var member = await FindReviewerAsync(company, command.ActorUserId, ct);
        if (member is null)
            throw ReviewError("finance_subscription_review_required");

        var approved = await _dbContext.ApprovalRequests.IgnoreQueryFilters().AsNoTracking().AnyAsync(item =>
            item.CompanyId == company && item.Id == command.ApprovalRequestId &&
            item.TargetEntityType == "action" && item.TargetEntityId == command.ToolExecutionAttemptId &&
            item.RequestedByUserId == command.ActorUserId && item.Status == ApprovalRequestStatus.Approved, ct);
        var attempt = await _dbContext.ToolExecutionAttempts.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == company && item.Id == command.ToolExecutionAttemptId &&
                item.AgentId == command.AgentId && item.ApprovalRequestId == command.ApprovalRequestId &&
                item.ToolName == action && item.Scope == "finance" && item.ActionType == ToolActionType.Execute, ct);
        if (!approved || attempt is null || !ApprovedArgumentsMatch(attempt, command))
            throw ReviewError("finance_subscription_review_required");

        var bill = await LoadBillForReadAsync(company, command.BillId, ct);
        if (bill is null) throw ReviewError("finance_subscription_review_unavailable");
        var receipt = await _dbContext.AuditEvents.IgnoreQueryFilters().AsNoTracking().AnyAsync(item =>
            item.CompanyId == company && item.RelatedToolExecutionAttemptId == command.ToolExecutionAttemptId &&
            item.RelatedApprovalRequestId == command.ApprovalRequestId && item.Action == auditAction, ct);
        if (receipt) return await BuildBillContextAsync(bill, ct);
        if (attempt.Status != ToolExecutionStatus.AwaitingApproval)
            throw ReviewError("finance_subscription_review_required");

        var evidence = await ReadActionAsync(company, bill, command.SubscriptionId, command.MatchId, command.DocumentId,
            member, command.AgentId, ct);
        if (evidence is null || !string.Equals(evidence.EvidenceHash, command.ExpectedEvidenceHash, StringComparison.Ordinal))
            throw ReviewError("finance_subscription_review_stale");

        var displayName = member.User?.DisplayName ?? (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv" ? "Ekonomianvändare" : "Finance user");
        if (command.MatchId is Guid matchId)
            return await DecideMatchCoreAsync(new(company, matchId, true, command.ActorUserId, displayName), ct, command);

        var summary = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv"
            ? "Granskat PDF-kvitto från den länkade leverantörsfakturan."
            : "Reviewed PDF receipt from the linked supplier bill.";
        return await LinkReceiptEvidenceCoreAsync(new(company, command.SubscriptionId, bill.Id, summary,
            command.ActorUserId, displayName), ct, command);
    }

    private async Task<SupplierSubscriptionReviewedAction?> ReadActionAsync(Guid company, FinanceBill bill,
        Guid subscriptionId, Guid? matchId, Guid? documentId, CompanyMembership member, Guid? agentId, CancellationToken ct)
    {
        if (!IsMatchableBill(bill)) return null;
        var agreement = await _dbContext.SupplierSubscriptions.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(item =>
            item.CompanyId == company && item.Id == subscriptionId && item.CounterpartyId == bill.CounterpartyId &&
            item.Currency == bill.Currency, ct);
        if (agreement is null) return null;
        var candidates = _dbContext.SupplierSubscriptionBillMatches.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == company && item.Status != SupplierSubscriptionMatchStatuses.Rejected);
        var reviewedMatch = matchId is Guid
            ? await candidates.SingleOrDefaultAsync(item => item.Id == matchId && item.BillId == bill.Id &&
                item.SubscriptionId == subscriptionId, ct) : null;
        if (matchId.HasValue && reviewedMatch is null) return null;

        var period = reviewedMatch?.ExpectedBillDateUtc ?? agreement.NextExpectedBillDateUtc;
        var others = await candidates.Where(item => item.BillId == bill.Id ||
                item.SubscriptionId == subscriptionId && item.ExpectedBillDateUtc == period)
            .OrderBy(item => item.Id).Take(101)
            .Select(item => new { item.Id, item.BillId, item.SubscriptionId, item.Status, item.MatchMethod, item.UpdatedUtc })
            .ToArrayAsync(ct);
        if (others.Length > 100 || others.Any(item => item.Id != matchId &&
            (item.Status == SupplierSubscriptionMatchStatuses.Confirmed || item.MatchMethod == SupplierSubscriptionMatchMethods.ReceiptEvidence)))
            return null;

        CompanyKnowledgeDocument? document = null;
        if (matchId.HasValue)
        {
            if (reviewedMatch!.Status != SupplierSubscriptionMatchStatuses.Confirmed &&
                (agreement.Status != SupplierSubscriptionStatuses.Active || reviewedMatch.ExpectedAmount != agreement.ExpectedAmount ||
                 reviewedMatch.ActualAmount != bill.Amount || reviewedMatch.ExpectedBillDateUtc != agreement.NextExpectedBillDateUtc))
                return null;
        }
        else
        {
            if (agreement.Status != SupplierSubscriptionStatuses.Active || !documentId.HasValue || bill.DocumentId != documentId ||
                others.Any(item => item.BillId == bill.Id))
                return null;
            document = await ReadReceiptAsync(company, documentId.Value, member, agentId, ct);
            if (document is null) return null;
        }

        var evidence = new
        {
            Company = company, Actor = member.UserId, Agent = agentId, member.Role,
            Bill = new { bill.Id, bill.CounterpartyId, bill.Currency, bill.Amount, bill.PaidAmount, bill.BillNumber,
                bill.DocumentId, bill.DocumentKind, bill.PostingStatus, bill.ReceivedUtc, bill.DueUtc, bill.UpdatedUtc },
            Agreement = new { agreement.Id, agreement.Status, agreement.ExpectedAmount, agreement.Cadence,
                agreement.BillingDay, agreement.NextExpectedBillDateUtc, agreement.AmountTolerance,
                agreement.DateToleranceDays, agreement.UpdatedUtc },
            Match = reviewedMatch is null ? null : new { reviewedMatch.Id, reviewedMatch.Status, reviewedMatch.ExpectedBillDateUtc,
                reviewedMatch.ExpectedAmount, reviewedMatch.ActualAmount, reviewedMatch.UpdatedUtc },
            Document = document is null ? null : new { document.Id, document.FileSizeBytes, document.StorageKey,
                document.CurrentChunkSetFingerprint, document.UpdatedUtc, document.IngestionStatus },
            RelatedMatches = others
        };
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(evidence))).ToLowerInvariant();
        return new(matchId.HasValue ? SupplierSubscriptionAgentToolIds.ConfirmBillMatch : SupplierSubscriptionAgentToolIds.LinkReceipt,
            bill.Id, agreement.Id, matchId, documentId, hash, period, reviewedMatch?.ExpectedAmount ?? agreement.ExpectedAmount,
            bill.Amount, bill.Currency);
    }

    private async Task<CompanyMembership?> FindReviewerAsync(Guid company, Guid actor, CancellationToken ct)
    {
        if (actor == Guid.Empty) return null;
        var member = await _dbContext.CompanyMemberships.IgnoreQueryFilters().AsNoTracking().Include(item => item.User)
            .SingleOrDefaultAsync(item => item.CompanyId == company && item.UserId == actor &&
                item.Status == CompanyMembershipStatus.Active, ct);
        return member is not null && FinanceAccess.CanApproveInvoices(member.Role.ToStorageValue()) ? member : null;
    }

    private async Task<CompanyKnowledgeDocument?> ReadReceiptAsync(Guid company, Guid docId, CompanyMembership member,
        Guid? agentId, CancellationToken ct)
    {
        if (_receiptAccess is null) return null;
        var document = await _dbContext.CompanyKnowledgeDocuments.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == company && item.Id == docId, ct);
        if (document is null || document.FileSizeBytes <= 0 ||
            !string.Equals(document.FileExtension.TrimStart('.'), "pdf", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(document.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase) ||
            document.IngestionStatus is not (CompanyKnowledgeDocumentIngestionStatus.ScanClean or
                CompanyKnowledgeDocumentIngestionStatus.Processing or CompanyKnowledgeDocumentIngestionStatus.Processed))
            return null;
        return _receiptAccess.CanAccess(new CompanyKnowledgeAccessContext(company, member.Id, member.UserId,
            member.Role.ToStorageValue(), ["finance", "accounting"], agentId), document) ? document : null;
    }

    private static bool ApprovedArgumentsMatch(ToolExecutionAttempt attempt, ApplyReviewedSupplierSubscriptionActionCommand command)
    {
        Guid? Id(string key) => Guid.TryParse(attempt.RequestPayload.GetValueOrDefault(key)?.ToString(), out var id) ? id : null;
        return Id("billId") == command.BillId && Id("subscriptionId") == command.SubscriptionId &&
            Id("matchId") == command.MatchId && Id("documentId") == command.DocumentId &&
            string.Equals(attempt.RequestPayload.GetValueOrDefault("expectedEvidenceHash")?.ToString(),
                command.ExpectedEvidenceHash, StringComparison.Ordinal);
    }

    private static SupplierSubscriptionReviewedActionException ReviewError(string code) => new(code);
}
