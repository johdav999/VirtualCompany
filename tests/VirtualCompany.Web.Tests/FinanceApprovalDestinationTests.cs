using System.Text.Json.Nodes;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class FinanceApprovalDestinationTests
{
    [Theory]
    [InlineData("supplier_bill_accounting", "supplier_bill_accounting_posting", "billId", "supplier-bills", "supplier-bill-approval")]
    [InlineData("task", "supplier_invoice_payment_proposal", "billId", "supplier-bills", "supplier-bill-approval")]
    [InlineData("task", "invoice_review", "invoiceId", "invoices", "invoice-requested-approval")]
    [InlineData("customer_invoice_accounting", "customer_invoice_accounting_posting", "invoiceId", "invoices", "invoice-requested-approval")]
    [InlineData("customer_invoice_draft", "customer_invoice_issue", null, "invoices/drafts", "invoice-draft-approval")]
    public void Exact_link_uses_the_business_record_and_keeps_the_approval(
        string targetType, string approvalType, string? contextKey, string route, string anchor)
    {
        var company = Guid.NewGuid();
        var record = Guid.NewGuid();
        var approval = new ApprovalRequestViewModel
        {
            Id = Guid.NewGuid(), CompanyId = company, TargetEntityType = targetType, ApprovalType = approvalType,
            TargetEntityId = contextKey is null ? record : Guid.NewGuid(), Status = "approved"
        };
        if (contextKey is not null) approval.ThresholdContext[contextKey] = record.ToString("N");

        var destination = FinanceApprovalDestination.Resolve(approval, company);

        Assert.NotNull(destination);
        Assert.Equal($"/finance/{route}/{record:D}?companyId={company:D}&approvalId={approval.Id:D}#{anchor}",
            destination.BuildHref(company, approval.Id));
        Assert.Null(FinanceApprovalDestination.Resolve(approval, Guid.NewGuid()));
        if (contextKey is null) return;
        approval.ThresholdContext[contextKey] = "unknown";
        Assert.Null(FinanceApprovalDestination.Resolve(approval, company));
    }

    [Fact]
    public void Posting_uses_the_record_in_the_approval_binding()
    {
        var company = Guid.NewGuid();
        var bill = Guid.NewGuid();
        var approval = new ApprovalRequestViewModel
        {
            Id = Guid.NewGuid(), CompanyId = company, TargetEntityType = "action", TargetEntityId = Guid.NewGuid(),
            ActionToolName = "finance.supplier_bills.post_approved_accounting"
        };
        var binding = new JsonObject
        {
            ["companyId"] = company.ToString(),
            ["executionId"] = approval.TargetEntityId.ToString(),
            ["approvalRequestId"] = approval.Id.ToString(),
            ["targetSnapshot"] = new JsonArray(new JsonObject
            {
                ["entityType"] = "supplier_bill_accounting", ["entityId"] = bill.ToString()
            })
        };
        approval.ThresholdContext["approvalBinding"] = binding;

        Assert.Equal(FinanceRoutes.BuildBillPostingApprovalPath(bill, company, approval.Id),
            FinanceApprovalDestination.Resolve(approval, company)?.BuildHref(company, approval.Id));
        binding["executionId"] = Guid.NewGuid().ToString();
        Assert.Null(FinanceApprovalDestination.Resolve(approval, company));
    }

    [Fact]
    public void Xero_source_must_be_an_exact_draft_in_the_same_company()
    {
        var company = Guid.NewGuid();
        var draft = Guid.NewGuid();
        var approval = new ApprovalRequestViewModel
        {
            Id = Guid.NewGuid(), CompanyId = company, TargetEntityType = "finance_integration_write",
            TargetEntityId = Guid.NewGuid(), ApprovalType = "finance_integration_write",
            ThresholdContext = new() { ["provider"] = "xero" },
            Review = new() { Evidence = [new() { Href = FinanceRoutes.BuildInvoiceDraftPath(draft, company) }] }
        };

        Assert.Equal(new FinanceApprovalDestination(FinanceApprovalKind.CustomerInvoiceXeroExport, draft),
            FinanceApprovalDestination.Resolve(approval, company));
        approval.Review.Evidence[0].Href = FinanceRoutes.BuildInvoiceDraftPath(draft, Guid.NewGuid());
        Assert.Null(FinanceApprovalDestination.Resolve(approval, company));
    }
}
