using System.Data;
using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Finance;

internal sealed class InvoiceReviewApprovalOutcome(VirtualCompanyDbContext db, IAuditEventWriter audit) : IInvoiceReviewApprovalOutcome
{
    public async Task<FinanceInvoice?> ApplyRecordedAsync(Guid companyId, Guid invoiceId, CancellationToken ct)
    {
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = db.Database.CurrentTransaction is null
                ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct)
                : null;
            var correlation = CompanyInvoiceReviewWorkflowService.BuildInvoiceReviewCorrelationId(companyId, invoiceId);
            var task = await db.WorkTasks.IgnoreQueryFilters().Where(candidate => candidate.CompanyId == companyId &&
                    candidate.CorrelationId == correlation && candidate.Type == CompanyInvoiceReviewWorkflowService.ReviewTaskType)
                .OrderByDescending(candidate => candidate.CreatedUtc).ThenByDescending(candidate => candidate.Id).FirstOrDefaultAsync(ct);
            if (task is null)
                return null;

            var approval = await db.ApprovalRequests.IgnoreQueryFilters().Include(candidate => candidate.Steps)
                .Where(candidate => candidate.CompanyId == companyId && candidate.TargetEntityType == "task" &&
                    candidate.TargetEntityId == task.Id && candidate.ApprovalType == "invoice_review")
                .OrderByDescending(candidate => candidate.CreatedUtc).ThenByDescending(candidate => candidate.Id).FirstOrDefaultAsync(ct);
            if (approval?.Status != ApprovalRequestStatus.Approved)
                return null;

            var invoice = await ApplyCoreAsync(approval, task, ct);
            if (invoice is null)
                return null;

            await db.SaveChangesAsync(ct);
            if (transaction is not null)
                await transaction.CommitAsync(ct);
            return invoice;
        });
    }

    public async Task<bool> ApplyAsync(ApprovalRequest approval, WorkTask task, CancellationToken ct) =>
        await ApplyCoreAsync(approval, task, ct) is not null;

    private async Task<FinanceInvoice?> ApplyCoreAsync(ApprovalRequest approval, WorkTask task, CancellationToken ct)
    {
        var evidence = approval.ThresholdContext;
        var reviewer = approval.Steps.LastOrDefault()?.DecidedByUserId;
        var originalHash = Read(approval.DecisionChain, "reviewMaterialHash");
        if (approval.Status != ApprovalRequestStatus.Approved || reviewer is null ||
            approval.ApprovalType != "invoice_review" || approval.TargetEntityType != "task" ||
            approval.TargetEntityId != task.Id || approval.CompanyId != task.CompanyId ||
            task.Type != CompanyInvoiceReviewWorkflowService.ReviewTaskType ||
            string.IsNullOrWhiteSpace(originalHash) || originalHash != Read(approval.DecisionChain, "lastReviewedMaterialHash") ||
            Read(evidence, "approvalLinkReason") != "invoice_review_requires_human_approval" ||
            !MatchesId(evidence, "companyId", task.CompanyId) || !MatchesId(evidence, "taskId", task.Id) ||
            !Guid.TryParse(Read(evidence, "invoiceId"), out var invoiceId) ||
            !MatchesId(task.InputPayload, "invoiceId", invoiceId) ||
            task.CorrelationId != CompanyInvoiceReviewWorkflowService.BuildInvoiceReviewCorrelationId(task.CompanyId, invoiceId))
            return null;

        var invoice = await db.FinanceInvoices.IgnoreQueryFilters().Include(candidate => candidate.Counterparty).SingleOrDefaultAsync(candidate =>
            candidate.CompanyId == approval.CompanyId && candidate.Id == invoiceId &&
            candidate.DocumentKind == FinanceDocumentKinds.Invoice && candidate.SourceSimulationEventRecordId == null, ct);
        if (invoice is null)
            return null;

        if (invoice.Status == "approved" && task.Status == WorkTaskStatus.Completed &&
            MatchesId(task.OutputPayload, "approvalRequestId", approval.Id))
            return invoice;

        if (invoice.PostingStatus != FinanceDocumentPostingStatuses.Draft || invoice.UpdatedUtc > approval.CreatedUtc ||
            invoice.Status != Read(evidence, "invoiceStatus") ||
            invoice.Currency != Read(evidence, "invoiceCurrency") || !MatchesId(evidence, "vendorId", invoice.CounterpartyId) ||
            !decimal.TryParse(Read(evidence, "invoiceAmount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) ||
            invoice.Amount != amount ||
            !DateTime.TryParse(Read(evidence, "invoiceDueUtc"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dueUtc) ||
            invoice.DueUtc != dueUtc)
            return null;

        invoice.ApproveForAccounting();
        var output = task.OutputPayload.Count == 0 ? evidence
            .Where(item => item.Key != "approvalLinkReason").ToDictionary(item => item.Key, item => item.Value) :
            new Dictionary<string, JsonNode?>(task.OutputPayload);
        output["approvalRequestId"] = JsonValue.Create(approval.Id);
        task.UpdateStatus(WorkTaskStatus.Completed, output, task.RationaleSummary, task.ConfidenceScore);
        await audit.WriteAsync(new AuditEventWriteRequest(approval.CompanyId, AuditActorTypes.User, reviewer.Value,
            "finance.invoice.review_approval_applied", "finance_invoice", invoice.Id.ToString("N"), AuditEventOutcomes.Succeeded,
            "The recorded invoice review was applied to the invoice.", ["approval_requests", "finance_invoices"],
            new Dictionary<string, string?> { ["approvalId"] = approval.Id.ToString("D") }, null, DateTime.UtcNow), ct);
        return invoice;
    }

    private static string? Read(IReadOnlyDictionary<string, JsonNode?> values, string key) =>
        values.GetValueOrDefault(key)?.ToString();

    private static bool MatchesId(IReadOnlyDictionary<string, JsonNode?> values, string key, Guid id) =>
        Guid.TryParse(Read(values, key), out var value) && value == id;
}
