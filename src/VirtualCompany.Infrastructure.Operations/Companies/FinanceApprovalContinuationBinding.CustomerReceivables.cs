using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using static VirtualCompany.Application.Finance.CustomerInvoiceWorkflowAgentTools;

namespace VirtualCompany.Infrastructure.Companies;

internal static partial class FinanceApprovalContinuationBinding
{
    internal static async Task<JsonArray?> BuildCustomerReceivablesTargetsAsync(
        VirtualCompanyDbContext db, ToolExecutionAttempt attempt, CancellationToken cancellationToken)
    {
        var company = attempt.CompanyId;
        var payload = attempt.RequestPayload;
        var invoiceId = ReadGuid(payload, "invoiceId");

        switch (attempt.ToolName)
        {
            case ManageSchedule:
            {
                var id = ReadGuid(payload, "scheduleId");
                var row = await db.CustomerInvoiceSchedules.IgnoreQueryFilters().AsNoTracking()
                    .Where(item => item.CompanyId == company && item.Id == id)
                    .Select(item => new
                    {
                        item.Id, item.Version, item.TemplateVersion, item.TemplateHash,
                        item.ApprovalRequestId, item.Status, item.AutoIssueEnabled, item.NextOccurrenceDate
                    }).SingleOrDefaultAsync(cancellationToken);
                return new JsonArray(CreateTarget("customer_invoice_schedule", id, row));
            }
            case SendReminder:
            {
                var id = ReadGuid(payload, "reminderDraftId");
                var row = await db.CustomerReminderDrafts.IgnoreQueryFilters().AsNoTracking()
                    .Where(item => item.CompanyId == company && item.Id == id && item.InvoiceId == invoiceId)
                    .Select(item => new
                    {
                        item.Id, item.InvoiceId, item.Version, item.SourceHash, item.ApprovalRequestId,
                        item.Status, item.RecipientEmail, item.PreparedOpenAmount, item.Currency,
                        Approval = db.ApprovalRequests.IgnoreQueryFilters()
                            .Where(approval => approval.CompanyId == company && approval.Id == item.ApprovalRequestId && approval.TargetEntityId == item.Id)
                            .Select(approval => new { approval.Id, approval.Status }).FirstOrDefault()
                    }).SingleOrDefaultAsync(cancellationToken);
                return new JsonArray(await InvoiceTarget(), CreateTarget("customer_reminder_draft", id, row));
            }
            case UpdateCollectionCase:
            {
                var id = ReadGuid(payload, "caseId");
                var row = await db.CustomerCollectionCases.IgnoreQueryFilters().AsNoTracking()
                    .Where(item => item.CompanyId == company && item.InvoiceId == invoiceId)
                    .Select(item => new
                    {
                        item.Id, item.InvoiceId, item.Version, item.Status, item.IsOnHold,
                        item.DisputeStatus, item.PromiseStatus, item.OwnerUserId, item.FollowUpDueUtc
                    }).SingleOrDefaultAsync(cancellationToken);
                return new JsonArray(await InvoiceTarget(), CreateTarget("customer_collection_case", id, row));
            }
            case ApplyAllocation:
            {
                var id = ReadGuid(payload, "paymentId");
                var payment = await db.Payments.IgnoreQueryFilters().AsNoTracking()
                    .Where(item => item.CompanyId == company && item.Id == id)
                    .Select(item => new { item.Id, item.Amount, item.Currency, item.Status, item.PaymentType, item.UpdatedUtc })
                    .SingleOrDefaultAsync(cancellationToken);
                var allocations = await db.PaymentAllocations.IgnoreQueryFilters().AsNoTracking()
                    .Where(item => item.CompanyId == company && (item.PaymentId == id || item.InvoiceId == invoiceId) && item.ReversedUtc == null)
                    .OrderBy(item => item.Id).Select(item => new
                    {
                        item.Id, item.Version, item.UpdatedUtc, item.AllocatedAmount, item.AllocatedPaymentAmount
                    }).ToArrayAsync(cancellationToken);
                return new JsonArray(await InvoiceTarget(), CreateTarget("finance_payment", id,
                    payment is null ? null : new { Payment = payment, Allocations = allocations }));
            }
            case ExecuteCorrection:
            {
                var id = ReadGuid(payload, "correctionId");
                var row = await db.CustomerInvoiceCorrections.IgnoreQueryFilters().AsNoTracking()
                    .Where(item => item.CompanyId == company && item.Id == id)
                    .Select(item => new { item.Id, item.InvoiceId, item.Version, item.SourceHash, item.Status, item.ApprovalRequestId })
                    .SingleOrDefaultAsync(cancellationToken);
                return new JsonArray(CreateTarget("customer_invoice_correction", id, row));
            }
            default:
                return null;
        }

        async Task<JsonObject> InvoiceTarget()
        {
            var row = await db.FinanceInvoices.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == company && item.Id == invoiceId)
                .Select(item => new
                {
                    item.Id, item.CounterpartyId, item.Amount, item.PaidAmount, item.Currency,
                    item.Status, item.SettlementStatus, item.PostingStatus, item.UpdatedUtc
                }).SingleOrDefaultAsync(cancellationToken);
            return CreateTarget("finance_invoice", invoiceId, row);
        }
    }
}
