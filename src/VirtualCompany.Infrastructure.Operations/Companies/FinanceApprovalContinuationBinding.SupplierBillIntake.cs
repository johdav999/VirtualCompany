using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Companies;

internal static partial class FinanceApprovalContinuationBinding
{
    private static async Task<JsonArray?> BuildSupplierBillIntakeTargetsAsync(
        VirtualCompanyDbContext db, ToolExecutionAttempt attempt, CancellationToken cancellationToken)
    {
        if (attempt.ToolName == SupplierBillIntakeAgentTools.ScanMailbox)
        {
            var connectionId = ReadGuid(attempt.RequestPayload, "connectionId");
            var connection = await db.MailboxConnections.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == attempt.CompanyId && item.Id == connectionId &&
                    item.Purpose == MailboxPurpose.Finance)
                .Select(item => new
                {
                    item.Id, item.UserId, item.Provider, item.Status, item.ExternalAccountConnectionId, item.EmailAddress,
                    item.IsPrimaryInbound, item.CapabilityFlags, item.ConfiguredFolders
                }).SingleOrDefaultAsync(cancellationToken);
            return new JsonArray(CreateTarget("finance_mailbox_connection", connectionId, connection));
        }

        if (attempt.ToolName is SupplierBillIntakeAgentTools.ApplyBusinessReview or SupplierBillIntakeAgentTools.RequestFortnoxRegistration or
            SupplierBillIntakeAgentTools.LinkSourcePdf)
        {
            var id = ReadGuid(attempt.RequestPayload, "inboxItemId");
            var record = await db.DetectedBills.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == attempt.CompanyId && item.Id == id)
                .Select(item => new
                {
                    item.Id, item.UpdatedUtc, item.SupplierName, item.InvoiceNumber, item.TotalAmount, item.Currency,
                    item.DuplicateCheckId, item.ValidationStatus, item.ReviewStatus, item.SourceAttachmentId,
                    Review = db.FinanceBillReviewStates.IgnoreQueryFilters().Where(state =>
                        state.CompanyId == attempt.CompanyId && state.DetectedBillId == item.Id)
                        .Select(state => new { state.Id, state.Status, state.UpdatedUtc }).FirstOrDefault(),
                    OperationalDocument = db.FinanceBills.IgnoreQueryFilters().Where(finance =>
                        finance.CompanyId == attempt.CompanyId && finance.SourceDetectedBillId == item.Id)
                        .Select(finance => new { finance.Id, finance.DocumentId }).FirstOrDefault()
                }).SingleOrDefaultAsync(cancellationToken);
            return new JsonArray(CreateTarget("supplier_bill_inbox", id, record));
        }

        if (attempt.ToolName != SupplierBillIntakeAgentTools.ApplyFortnoxDraftAction)
            return null;

        var billId = ReadGuid(attempt.RequestPayload, "billId");
        var bill = await db.FinanceBills.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == attempt.CompanyId && item.Id == billId)
            .Select(item => new
            {
                item.Id, item.UpdatedUtc, item.DocumentId, item.PostingStatus, item.SettlementStatus, item.CounterpartyId,
                item.BillNumber, item.Amount, item.Currency, item.PaidAmount,
                Draft = db.SupplierInvoiceDraftActions.IgnoreQueryFilters().Where(action =>
                    action.CompanyId == attempt.CompanyId && action.BillId == item.Id)
                    .Select(action => new { action.Id, action.Status, action.UpdatedUtc }).FirstOrDefault(),
                Attachment = db.SupplierInvoiceSourceDocumentAttachments.IgnoreQueryFilters().Where(attachment =>
                    attachment.CompanyId == attempt.CompanyId && attachment.BillId == item.Id)
                    .Select(attachment => new { attachment.Id, attachment.Status, attachment.UpdatedUtc }).FirstOrDefault()
            }).SingleOrDefaultAsync(cancellationToken);
        return new JsonArray(CreateTarget("supplier_bill_fortnox_draft", billId, bill));
    }
}
