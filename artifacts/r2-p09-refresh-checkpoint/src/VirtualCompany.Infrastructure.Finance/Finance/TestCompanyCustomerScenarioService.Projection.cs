using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class TestCompanyCustomerScenarioService
{
    private async Task<TestCompanyCustomerScenarioRunDto> ProjectAsync(TestCompanyRun r, CancellationToken ct)
    {
        var p = Parameters(r); var invoice = await db.FinanceInvoices.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.CompanyId == r.CompanyId && x.Id == p.InvoiceId, ct);
        var remaining = await RemainingAsync(invoice, ct);
        var status = r.Status;
        var steps = r.Steps.OrderBy(x => x.Order).Select(x => new TestCompanyCustomerScenarioStepDto(x.Key, x.Status,
            x.Status == "completed" ? p.Scenario == "customer_overdue" ? "follow_up_prepared" : "receipt_reconciled" : x.FailureCode ?? x.WaitingCondition,
            x.FailureMessage, x.Records.Select(y => new TestCompanyCustomerScenarioRecordDto(y.RecordType, y.RecordId, RecordPath(y.RecordType, y.RecordId, p.InvoiceId))).ToArray())).ToArray();
        if (p.Scenario == "customer_full_receipt" && r.Steps.All(x => x.Status == "completed") && remaining > 0)
            steps = [.. steps, new("remaining_balance", "waiting", "underpayment", "The real receipts were reconciled but a balance remains. Use a new scenario for the actual remainder.", [])];
        if (status is not ("completed" or "failed") && await db.CompanyOutboxMessages.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == r.CompanyId && x.CorrelationId == r.CorrelationId && x.Topic == VirtualCompany.Application.Finance.TestCompanyCustomerScenarioRequestedMessage.Topic && x.Status == CompanyOutboxMessageStatus.Failed, ct))
        {
            status = "waiting";
            steps = [.. steps, new("dispatch", "waiting", "dispatch_recovery_required", "A durable instruction failed or exhausted its attempts. Review worker, generation and binding diagnostics, then resume the original run. Issued or reconciled dependencies require a fresh company if reset is blocked.", [])];
        }
        var sourceApproval = invoice.SourceDraftId.HasValue ? await db.CustomerInvoiceDrafts.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == r.CompanyId && x.Id == invoice.SourceDraftId).Select(x => x.ApprovalRequestId).SingleOrDefaultAsync(ct) : null;
        var profile = await db.CustomerInvoiceAccountingProfiles.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == r.CompanyId && x.InvoiceId == invoice.Id, ct);
        var sourceRecords = new List<TestCompanyCustomerScenarioRecordDto> { new("finance_invoice", invoice.Id, InvoicePath(invoice.Id)) };
        if (invoice.SourceDraftId.HasValue) sourceRecords.Add(new("customer_invoice_draft", invoice.SourceDraftId.Value, "/finance/invoices/drafts/" + invoice.SourceDraftId.Value));
        if (sourceApproval.HasValue) sourceRecords.Add(new("approval_request", sourceApproval.Value, "/approvals?approvalId=" + sourceApproval.Value));
        if (profile?.LedgerEntryId is { } ledger) sourceRecords.Add(new("ledger_entry", ledger, RecordPath("ledger_entry", ledger, invoice.Id)));
        return new(r.Id, r.CompanyId, r.ExecutionGeneration, p, status, remaining, invoice.SettlementStatus,
            [new("native_invoice", "completed", "native_invoice_issued", null, sourceRecords), .. steps]);
    }
    private static string? RecordPath(string type, Guid id, Guid invoiceId) => type switch
    {
        "finance_invoice" => InvoicePath(id),
        "bank_transaction" => "/finance/accounting/reconciliation/" + id,
        "payment" => "/finance/payments/" + id,
        "payment_allocation" => InvoicePath(invoiceId),
        "ledger_entry" => "/finance/accounting/journal?journalId=" + id,
        "approval_request" => "/approvals?approvalId=" + id,
        "collection_case" or "reminder_draft" => InvoicePath(invoiceId),
        _ => null
    };
}
