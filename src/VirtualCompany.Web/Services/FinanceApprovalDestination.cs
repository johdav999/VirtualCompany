using System.Text.Json.Nodes;

namespace VirtualCompany.Web.Services;

internal enum FinanceApprovalKind
{
    SupplierBillAccounting,
    SupplierBillPayment,
    SupplierBillPosting,
    CustomerInvoiceReview,
    CustomerInvoiceAccounting,
    CustomerInvoiceDraft,
    CustomerInvoiceXeroExport
}

internal sealed record FinanceApprovalDestination(FinanceApprovalKind Kind, Guid RecordId)
{
    public string OpenLabel => Kind switch
    {
        FinanceApprovalKind.SupplierBillAccounting or FinanceApprovalKind.SupplierBillPayment or
            FinanceApprovalKind.SupplierBillPosting => "OpenSupplierBill",
        FinanceApprovalKind.CustomerInvoiceDraft or FinanceApprovalKind.CustomerInvoiceXeroExport => "OpenCustomerInvoiceDraft",
        _ => "OpenInvoice"
    };

    public string BuildHref(Guid companyId, Guid approvalId) => Kind switch
    {
        FinanceApprovalKind.SupplierBillPosting => FinanceRoutes.BuildBillPostingApprovalPath(RecordId, companyId, approvalId),
        FinanceApprovalKind.SupplierBillAccounting or FinanceApprovalKind.SupplierBillPayment =>
            WithApproval(FinanceRoutes.BuildBillDetailPath(RecordId, companyId), approvalId, "supplier-bill-approval"),
        FinanceApprovalKind.CustomerInvoiceDraft =>
            WithApproval(FinanceRoutes.BuildInvoiceDraftPath(RecordId, companyId), approvalId, "invoice-draft-approval"),
        FinanceApprovalKind.CustomerInvoiceXeroExport =>
            $"{FinanceRoutes.BuildInvoiceDraftPath(RecordId, companyId)}&exportApprovalId={approvalId:D}#invoice-xero-export",
        _ => WithApproval(FinanceRoutes.BuildInvoiceDetailPath(RecordId, companyId), approvalId, "invoice-requested-approval")
    };

    public static FinanceApprovalDestination? Resolve(ApprovalRequestViewModel approval, Guid companyId)
    {
        if (companyId == Guid.Empty || approval.CompanyId != companyId ||
            approval.Id == Guid.Empty || approval.TargetEntityId == Guid.Empty)
            return null;

        return (approval.TargetEntityType, approval.ApprovalType) switch
        {
            ("supplier_bill_accounting", "supplier_bill_accounting_posting") =>
                FromContext(FinanceApprovalKind.SupplierBillAccounting, approval, "billId"),
            ("task", "supplier_invoice_payment_proposal") =>
                FromContext(FinanceApprovalKind.SupplierBillPayment, approval, "billId"),
            ("task", "invoice_review") =>
                FromContext(FinanceApprovalKind.CustomerInvoiceReview, approval, "invoiceId"),
            ("customer_invoice_accounting", "customer_invoice_accounting_posting") =>
                FromContext(FinanceApprovalKind.CustomerInvoiceAccounting, approval, "invoiceId"),
            ("customer_invoice_draft", "customer_invoice_issue") =>
                new(FinanceApprovalKind.CustomerInvoiceDraft, approval.TargetEntityId),
            ("finance_integration_write" or "fortnox_write", "finance_integration_write")
                when approval.ThresholdContext.GetValueOrDefault("provider")?.ToString() == "xero" =>
                ResolveXeroDraft(approval),
            ("action", _) when approval.ActionToolName == "finance.supplier_bills.post_approved_accounting" =>
                ResolveSupplierPosting(approval),
            _ => null
        };
    }

    public static Guid? ContextId(ApprovalRequestViewModel approval, string key) =>
        ReadId(approval.ThresholdContext.GetValueOrDefault(key));

    private static FinanceApprovalDestination? FromContext(
        FinanceApprovalKind kind, ApprovalRequestViewModel approval, string key) =>
        ContextId(approval, key) is Guid id ? new(kind, id) : null;

    private static FinanceApprovalDestination? ResolveSupplierPosting(ApprovalRequestViewModel approval)
    {
        if (approval.ThresholdContext.GetValueOrDefault("approvalBinding") is not JsonObject binding ||
            ReadId(binding["companyId"]) != approval.CompanyId ||
            ReadId(binding["approvalRequestId"]) != approval.Id ||
            ReadId(binding["executionId"]) != approval.TargetEntityId ||
            binding["targetSnapshot"] is not JsonArray { Count: 1 } targets ||
            targets[0] is not JsonObject target || target["entityType"]?.ToString() != "supplier_bill_accounting" ||
            ReadId(target["entityId"]) is not Guid billId)
            return null;

        // The supplier bill detail API independently verifies this binding against the execution.
        return new(FinanceApprovalKind.SupplierBillPosting, billId);
    }

    private static Guid? ReadId(JsonNode? value) =>
        Guid.TryParse(value?.ToString(), out var id) && id != Guid.Empty ? id : null;

    private static FinanceApprovalDestination? ResolveXeroDraft(ApprovalRequestViewModel approval)
    {
        const string prefix = "/finance/invoices/drafts/";
        var source = approval.Review?.Evidence.Select(item => FinanceJourneyRoutes.Normalize(item.Href, approval.CompanyId))
            .OfType<string>()
            .Select(href => href.Split('?', '#')[0])
            .Where(path => path.StartsWith(prefix, StringComparison.Ordinal))
            .Distinct()
            .Take(2)
            .ToArray();

        return source is [var path] && Guid.TryParseExact(path[prefix.Length..], "D", out var draftId) && draftId != Guid.Empty
            ? new(FinanceApprovalKind.CustomerInvoiceXeroExport, draftId)
            : null;
    }

    private static string WithApproval(string path, Guid approvalId, string anchor) =>
        $"{path}&approvalId={approvalId:D}#{anchor}";
}
