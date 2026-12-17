using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Pages.Finance;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class CustomerInvoiceWorkspaceTests
{
    [Theory]
    [InlineData("review", "#invoice-review-approval")]
    [InlineData("journal", "#invoice-accounting")]
    [InlineData("refund", null)]
    public void Decision_stays_on_the_invoice_refreshes_the_matching_step_and_does_not_post_or_execute(string stage, string? anchor)
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        using var handler = new InvoiceHandler(stage);
        var page = handler.Render(context);
        var location = context.Services.GetRequiredService<NavigationManager>().Uri;
        var approve = page.WaitForElement(".inline-finance-approval .vc-decision-actions .btn-primary");
        if (anchor is not null)
            Assert.Equal(anchor, page.Find(".invoice-progress__next a").GetAttribute("href"));
        if (stage == "journal")
        {
            Assert.Empty(page.FindAll("#accounting-period, .invoice-accounting-line, .invoice-accounting-ready"));
            Assert.Contains("Retained revenue", page.Find(".invoice-journal-preview").TextContent);
            Assert.Contains("Journal approval", page.Find(".vc-decision-heading h2").TextContent);
        }
        Assert.Empty(handler.Writes);
        approve.Click();
        page.WaitForAssertion(() =>
        {
            Assert.Contains(page.FindAll(".invoice-detail-card .alert-success[role=status]"),
                element => element.TextContent.Trim() == "This decision has been recorded.");
            Assert.Empty(page.FindAll(".vc-decision-actions"));
            if (stage == "journal") Assert.Contains("Post", page.Find(".invoice-accounting-ready").TextContent);
            if (stage == "review") Assert.True(page.Find("#invoice-review-details").HasAttribute("open"));
            if (stage == "refund") Assert.Contains("Approved", page.Find(".correction-list").TextContent);
        });
        Assert.Equal(location, context.Services.GetRequiredService<NavigationManager>().Uri);
        var decision = Assert.Single(handler.Writes);
        Assert.Equal(handler.ApprovalId, decision.ApprovalId);
        Assert.Equal(handler.Step, decision.StepId);
        Assert.Equal("review-bound-token", decision.ReviewToken);
        Assert.Equal("approve", decision.Decision);
        Assert.NotNull(decision.ClientRequestId);
    }

    [Theory]
    [InlineData("review", "invoice")]
    [InlineData("review", "target")]
    [InlineData("journal", "invoice")]
    [InlineData("journal", "company")]
    [InlineData("journal", "target")]
    [InlineData("journal", "hash")]
    [InlineData("journal", "version")]
    [InlineData("journal", "token")]
    [InlineData("journal", "permission")]
    [InlineData("journal", "reviewer")]
    [InlineData("refund", "target")]
    [InlineData("refund", "amount")]
    public void Invalid_or_read_only_approval_cannot_be_decided_on_the_invoice(string stage, string fault)
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        using var handler = new InvoiceHandler(stage, fault);
        var page = handler.Render(context);
        page.WaitForElement(".inline-finance-approval .vc-decision-review, .inline-finance-approval [role=alert]");
        Assert.Empty(page.FindAll(".vc-decision-actions"));
        Assert.Empty(handler.Writes);
    }

    [Theory]
    [InlineData("review", null, true)]
    [InlineData("journal", null, true)]
    [InlineData("journal", "version", false)]
    [InlineData("review", "target", false)]
    [InlineData("review", "invoice", false)]
    public void Exact_approval_link_opens_one_bound_review_on_the_invoice(string stage, string? fault, bool canDecide)
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        using var handler = new InvoiceHandler(stage, fault);
        var page = handler.Render(context, openApproval: true);
        page.WaitForElement("#invoice-requested-approval .vc-decision-review, #invoice-requested-approval [role=alert]");
        Assert.Single(page.FindAll(".inline-finance-approval"));
        Assert.Equal(canDecide, page.FindAll(".vc-decision-actions").Count == 1);
        Assert.Empty(handler.Writes);
    }

    [Fact]
    public void Search_filters_the_loaded_invoices_without_losing_the_selected_record()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        using var handler = new InvoiceHandler("journal");
        var page = handler.Render(context);
        var search = page.WaitForElement(".invoice-list-search input");
        search.Input("other");
        Assert.Contains("INV-102", Assert.Single(page.FindAll(".invoice-list-item")).TextContent);
        Assert.Contains("INV-101", page.Find(".invoice-detail-panel").TextContent);
        search.Input("no match");
        Assert.Empty(page.FindAll(".invoice-list-item"));
        Assert.NotEmpty(page.Find(".invoice-list [role=status]").TextContent);
        search.Input("inv-101");
        Assert.Equal("page", Assert.Single(page.FindAll(".invoice-list-item")).GetAttribute("aria-current"));
        Assert.Empty(handler.Writes);
    }

    private sealed class InvoiceHandler(string stage, string? fault = null) : HttpMessageHandler
    {
        public readonly Guid ApprovalId = Guid.NewGuid(), Step = Guid.NewGuid();
        private readonly Guid company = Guid.NewGuid(), invoice = Guid.NewGuid(), target = Guid.NewGuid(), correction = Guid.NewGuid();
        public readonly List<ApprovalDecisionRequest> Writes = [];
        private bool Recorded => Writes.Count > 0;
        private string Status => Recorded ? "approved" : "pending";

        public IRenderedComponent<InvoicesPage> Render(TestContext context, bool openApproval = false)
        {
            var client = new HttpClient(this, disposeHandler: false) { BaseAddress = new("http://localhost/") };
            context.Services.AddSingleton(new FinanceAccessResolver());
            context.Services.AddSingleton(new OnboardingApiClient(client));
            context.Services.AddSingleton(new FinanceApiClient(client));
            context.Services.AddSingleton(new ApprovalApiClient(client));
            var href = $"/finance/invoices/{invoice}?companyId={company}";
            if (openApproval) href += $"&approvalId={ApprovalId}#invoice-requested-approval";
            context.Services.GetRequiredService<NavigationManager>().NavigateTo(href);
            return context.RenderComponent<InvoicesPage>(p => p.Add(x => x.CompanyId, company).Add(x => x.InvoiceId, invoice));
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            var finance = $"/internal/companies/{company}/finance";
            var approval = $"/api/companies/{company}/approvals/{ApprovalId}";
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal(approval + "/decisions", path);
                Writes.Add((await request.Content!.ReadFromJsonAsync<ApprovalDecisionRequest>(token))!);
                return Json(new { approval = Review() });
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            if (path == "/api/auth/me")
            {
                var member = new { companyId = company, companyName = "Sample", membershipRole = "owner", membershipId = Guid.NewGuid(), status = "active" };
                return Json(new { memberships = new[] { member }, activeCompany = member });
            }
            if (path == finance + "/invoices")
                return Json(new[] {
                    new FinanceInvoiceResponse { Id = invoice, InvoiceNumber = "INV-101", CounterpartyName = "Customer", Currency = "SEK", Status = "approved" },
                    new FinanceInvoiceResponse { Id = Guid.NewGuid(), InvoiceNumber = "INV-102", CounterpartyName = "Other", Currency = "SEK", Status = "paid" }
                });
            if (path == finance + $"/invoices/{invoice}") return Json(Detail());
            if (path == finance + $"/invoices/{invoice}/accounting/reference-data")
                return Json(new { invoiceId = invoice, documentCurrency = "SEK", baseCurrency = "SEK", grossAmount = 100 });
            if (path == finance + "/accounting/customer-invoice-corrections")
                return Json(new { items = new[] { new {
                    id = correction, invoiceId = invoice, companyId = company, correctionType = "refund", status = "awaiting_approval",
                    amount = 100, currency = "SEK", reason = "Return", sourceVersion = "1", sourceHash = "source",
                    approvalRequestId = ApprovalId, approvalStatus = Status, taskId = target
                } } });
            if (path == approval) return Json(Review());
            return new(HttpStatusCode.NotFound);
        }

        private FinanceInvoiceDetailResponse Detail() => new()
        {
            Id = invoice, InvoiceNumber = "INV-101", CounterpartyName = "Customer", Currency = "SEK", Amount = 100,
            Status = stage == "review" ? "pending_approval" : "approved", Source = "manual",
            LinkedDocument = new() { AccessState = "available", Document = new() { Id = Guid.NewGuid() } },
            Permissions = new() { CanChangeInvoiceApprovalStatus = fault != "permission" },
            WorkflowContext = stage != "review" ? null : new() {
                TaskId = target, ApprovalRequestId = ApprovalId, ApprovalStatus = Status, CanNavigateToApproval = true
            },
            Accounting = new()
            {
                InvoiceId = invoice, ProfileId = target, SourceVersion = 1, CanPost = stage == "journal" && Recorded,
                LedgerEntryId = stage == "refund" ? Guid.NewGuid() : null,
                Approval = stage == "journal" ? new(ApprovalId, Status, 1, "bound", DateTime.UtcNow, null) : null,
                JournalLines = [new() { Description = "Retained revenue", Currency = "SEK", CreditAmount = 100 }]
            }
        };

        private ApprovalRequestViewModel Review() => new()
        {
            CompanyId = fault == "company" ? Guid.NewGuid() : company, Id = ApprovalId, Status = Status,
            TargetEntityType = stage == "journal" ? "customer_invoice_accounting" : "task",
            ApprovalType = stage switch { "journal" => "customer_invoice_accounting_posting", "refund" => "customer_invoice_refund", _ => "invoice_review" },
            TargetEntityId = fault == "target" ? Guid.NewGuid() : target,
            ThresholdContext = new()
            {
                ["invoiceId"] = (fault == "invoice" ? Guid.NewGuid() : invoice).ToString("N"),
                ["sourceVersion"] = fault == "version" ? "2" : "1", ["payloadHash"] = fault == "hash" ? "changed" : "bound",
                ["sourceHash"] = "source", ["correctionId"] = correction.ToString(), ["amount"] = fault == "amount" ? 99 : 100, ["currency"] = "SEK"
            },
            CurrentStep = Recorded ? null : new() { Id = Step, Status = "pending" },
            Review = new() { CanDecide = !Recorded && fault != "reviewer", Token = fault == "token" ? "" : "review-bound-token" }
        };

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }
}
