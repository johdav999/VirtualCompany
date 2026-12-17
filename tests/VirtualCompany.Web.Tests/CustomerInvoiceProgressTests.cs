using Bunit;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Components.Finance;

namespace VirtualCompany.Web.Tests;

public sealed class CustomerInvoiceProgressTests
{
    [Fact]
    public void Test_copy_is_linked_but_the_workflow_still_requires_the_original()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var invoice = new FinanceInvoiceDetailResponse
        {
            Status = "approved",
            LinkedDocument = new() { AccessState = "test_copy", Document = new() },
            Accounting = new() { CanPost = true }
        };
        var result = context.RenderComponent<CustomerInvoiceProgress>(parameters => parameters
            .Add(component => component.Invoice, invoice));

        Assert.Contains("Test copy attached", result.Find("[aria-current='step']").TextContent);
        Assert.Contains("Link the original invoice PDF before posting.", result.Find(".invoice-progress__next").TextContent);
        Assert.Equal("Replace test copy", result.Find(".invoice-progress__next a").TextContent.Trim());
    }

    [Fact]
    public void Approved_invoice_with_missing_evidence_shows_what_still_blocks_posting()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var invoice = new FinanceInvoiceDetailResponse
        {
            Status = "approved",
            PostingStatus = "draft",
            LinkedDocument = new() { AccessState = "missing" },
            Accounting = new() { CanSubmit = true }
        };
        var preview = new CustomerInvoiceAccountingPreviewResponse
        {
            Issues = [new("customer_invoice_evidence_required", "Source evidence is required.", true)]
        };

        var result = context.RenderComponent<CustomerInvoiceProgress>(parameters => parameters
            .Add(component => component.Invoice, invoice)
            .Add(component => component.Preview, preview));

        var steps = result.FindAll("ol > li");
        Assert.Equal(4, steps.Count);
        Assert.Equal("complete", steps[0].GetAttribute("data-state"));
        Assert.Contains("Approved", steps[0].TextContent);
        Assert.Equal("step", steps[1].GetAttribute("aria-current"));
        Assert.Contains("Missing", steps[1].TextContent, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Not started", steps[2].TextContent);
        Assert.Contains("Waiting", steps[3].TextContent);
        Assert.Contains("Attach the source invoice document before posting.", result.Markup);
        Assert.Equal("#invoice-linked-document", result.Find(".invoice-progress__next a").GetAttribute("href"));
    }

    [Fact]
    public void Pending_journal_opens_its_own_approval_and_a_posted_ledger_has_no_remaining_action()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var invoice = new FinanceInvoiceDetailResponse
        {
            Status = "approved",
            LinkedDocument = new() { AccessState = "available", Document = new() },
            Accounting = new() { Approval = new(Guid.NewGuid(), "pending", 1, "review-version", DateTime.UtcNow, null) }
        };
        const string journalApprovalHref = "/work?tab=approvals&itemId=678f7f21-e723-4b13-a853-ad0f871fa4ed";
        var result = context.RenderComponent<CustomerInvoiceProgress>(parameters => parameters
            .Add(component => component.Invoice, invoice)
            .Add(component => component.ReviewHref, "/work?tab=approvals&itemId=ed06f8e9-42eb-4b75-b392-2416a97dd125")
            .Add(component => component.AccountingApprovalHref, journalApprovalHref));

        Assert.Contains("Journal approval", result.Find("[aria-current='step']").TextContent);
        Assert.Equal(journalApprovalHref, result.Find(".invoice-progress__next a").GetAttribute("href"));

        invoice.Accounting = new() { LedgerEntryId = Guid.NewGuid(), Status = "posted" };
        result.SetParametersAndRender(parameters => parameters.Add(component => component.Invoice, invoice));
        Assert.Empty(result.FindAll(".invoice-progress__next"));
        Assert.Contains("Posted", result.FindAll("ol > li")[3].TextContent);
    }
}
