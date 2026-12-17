using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Companies;

internal static partial class FinanceApprovalContinuationBinding
{
    internal static async Task<JsonArray?> BuildSupplierSubscriptionTargetsAsync(VirtualCompanyDbContext db,
        ToolExecutionAttempt attempt, CancellationToken ct)
    {
        if (!SupplierSubscriptionAgentToolIds.Commands.Contains(attempt.ToolName)) return null;
        var company = attempt.CompanyId;
        var args = attempt.RequestPayload;
        var billId = ReadGuid(args, "billId");
        var subscriptionId = ReadGuid(args, "subscriptionId");
        var bill = await db.FinanceBills.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == company && item.Id == billId)
            .Select(item => new { item.Id, item.CounterpartyId, item.DocumentId, item.Amount, item.Currency,
                item.DocumentKind, item.PostingStatus, item.UpdatedUtc }).SingleOrDefaultAsync(ct);
        var agreement = await db.SupplierSubscriptions.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == company && item.Id == subscriptionId)
            .Select(item => new { item.Id, item.CounterpartyId, item.Status, item.ExpectedAmount, item.Currency,
                item.NextExpectedBillDateUtc, item.UpdatedUtc }).SingleOrDefaultAsync(ct);
        var matches = await db.SupplierSubscriptionBillMatches.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == company && item.BillId == billId && item.Status != SupplierSubscriptionMatchStatuses.Rejected)
            .OrderBy(item => item.Id).Take(101)
            .Select(item => new { item.Id, item.SubscriptionId, item.Status, item.MatchMethod, item.UpdatedUtc })
            .ToArrayAsync(ct);
        var targets = new JsonArray(CreateTarget("finance_bill", billId, bill),
            CreateTarget("supplier_subscription", subscriptionId, agreement), CreateTarget("supplier_subscription_bill_matches", billId, matches));
        if (attempt.ToolName == SupplierSubscriptionAgentToolIds.ConfirmBillMatch)
        {
            var matchId = ReadGuid(args, "matchId");
            var match = matches.SingleOrDefault(item => item.Id == matchId && item.SubscriptionId == subscriptionId);
            targets.Add(CreateTarget("supplier_subscription_match", matchId, match));
        }
        else
        {
            var documentId = ReadGuid(args, "documentId");
            var document = bill?.DocumentId == documentId && documentId.HasValue
                ? await db.CompanyKnowledgeDocuments.IgnoreQueryFilters().AsNoTracking()
                    .Where(item => item.CompanyId == company && item.Id == documentId)
                    .Select(item => new { item.Id, item.StorageKey, item.FileSizeBytes, item.IngestionStatus,
                        item.CurrentChunkSetFingerprint, item.UpdatedUtc }).SingleOrDefaultAsync(ct) : null;
            targets.Add(CreateTarget("supplier_receipt_document", documentId, document));
        }
        return targets;
    }
}
