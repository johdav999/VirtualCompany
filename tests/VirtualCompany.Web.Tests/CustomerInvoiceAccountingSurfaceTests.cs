namespace VirtualCompany.Web.Tests;

public sealed class CustomerInvoiceAccountingSurfaceTests
{
    [Fact]
    public void Invoice_surface_separates_native_accounting_payment_and_provider_states()
    {
        var page = Read("src", "VirtualCompany.Web", "Pages", "Finance", "InvoicesPage.razor");
        var code = Read("src", "VirtualCompany.Web", "Pages", "Finance", "InvoicesPage.razor.cs");
        var css = Read("src", "VirtualCompany.Web", "wwwroot", "css", "app.css");

        Assert.Contains("FinanceText[\"InvoiceAccountingStatus\"", page, StringComparison.Ordinal);
        Assert.Contains("PaymentStatus", page, StringComparison.Ordinal);
        Assert.Contains("FinanceText[\"DeliveryAndProviderStatus\"", page, StringComparison.Ordinal);
        Assert.Contains("FinanceText[\"FinanceScreenPreviewJournal\"", page, StringComparison.Ordinal);
        Assert.Contains("FinanceText[\"ReportDesignerSubmit\"", page, StringComparison.Ordinal);
        Assert.Contains("FinanceText[\"PostToLedger\"", page, StringComparison.Ordinal);
        Assert.Contains("FinanceText[\"CreateCreditNote\"", page, StringComparison.Ordinal);
        Assert.Contains("FinanceText[\"OpenJournal\"", page, StringComparison.Ordinal);
        Assert.Contains("FinanceText[\"PostedJournalFacts\"", page, StringComparison.Ordinal);
        Assert.Contains("FinanceText[\"OpenOriginalInvoice\"", page, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\"", page, StringComparison.Ordinal);
        Assert.Contains("CustomerInvoiceAccountingApiRequest", code, StringComparison.Ordinal);
        Assert.Contains("PostCustomerInvoiceAccountingAsync", code, StringComparison.Ordinal);
        Assert.Contains("CreateCustomerCreditNoteAsync", code, StringComparison.Ordinal);
        Assert.Contains("@media", css, StringComparison.Ordinal);
        Assert.DoesNotContain("Fortnox" + " required", page, StringComparison.OrdinalIgnoreCase);

        var journalPage = Read("src", "VirtualCompany.Web", "Pages", "Finance", "AccountingJournalsPage.razor");
        var journalCode = Read("src", "VirtualCompany.Web", "Pages", "Finance", "AccountingJournalsPage.razor.cs");
        Assert.Contains("FinanceText[\"OpenSourceInvoice\"]", journalPage, StringComparison.Ordinal);
        Assert.Contains("FinanceText[\"OpenOriginalJournal\"]", journalPage, StringComparison.Ordinal);
        Assert.Contains("SupplyParameterFromQuery", journalCode, StringComparison.Ordinal);
        Assert.Contains("journalId", journalCode, StringComparison.Ordinal);
    }

    [Fact]
    public void Client_exposes_the_complete_invoice_accounting_workflow()
    {
        var client = Read("src", "VirtualCompany.Web", "Services", "FinanceApiClient.InvoicesAndCounterparties.cs");

        Assert.Contains("GetCustomerInvoiceAccountingReferenceDataAsync", client, StringComparison.Ordinal);
        Assert.Contains("PreviewCustomerInvoiceAccountingAsync", client, StringComparison.Ordinal);
        Assert.Contains("SubmitCustomerInvoiceAccountingAsync", client, StringComparison.Ordinal);
        Assert.Contains("PostCustomerInvoiceAccountingAsync", client, StringComparison.Ordinal);
        Assert.Contains("CreateCustomerCreditNoteAsync", client, StringComparison.Ordinal);
        Assert.Contains("GetCustomerInvoiceReceivableReconciliationAsync", client, StringComparison.Ordinal);
    }

    [Fact]
    public void Invoice_accounting_editor_responds_to_the_detail_panel_width()
    {
        var css = Read("src", "VirtualCompany.Web", "wwwroot", "css", "app.css");

        Assert.Contains("container-name: invoice-detail", css, StringComparison.Ordinal);
        Assert.Contains("@container invoice-detail (max-width: 560px)", css, StringComparison.Ordinal);
        Assert.Contains(".invoice-accounting-grid > *", css, StringComparison.Ordinal);
        Assert.Contains(".invoice-accounting-line > *", css, StringComparison.Ordinal);
        Assert.Contains("grid-template-columns: minmax(0, 1fr)", css, StringComparison.Ordinal);
    }

    [Fact]
    public void Screenshot_first_reference_is_saved_with_its_generation_prompt()
    {
        Assert.True(File.Exists(Path.Combine(Root(), "docs", "design", "references", "customer-invoice-accounting-reference.png")));
        var prompt = Read("docs", "design", "references", "customer-invoice-accounting-reference-prompt.md");
        Assert.Contains("Accounting status", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("accounting preview", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Fortnox", prompt, StringComparison.OrdinalIgnoreCase);
    }

    private static string Read(params string[] segments) => File.ReadAllText(Path.Combine([Root(), .. segments]));
    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException();
    }
}
