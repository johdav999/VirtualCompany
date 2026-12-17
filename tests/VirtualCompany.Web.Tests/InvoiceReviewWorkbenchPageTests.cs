using System.Net;
using System.Net.Http.Json;
using System.Web;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Web.Pages.Finance;
using VirtualCompany.Web.Services;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed class InvoiceReviewWorkbenchPageTests
{
    [Fact]
    public void Spiris_invoice_detail_keeps_its_provider_balance_when_outside_the_list_page()
    {
        var company = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var detail = new FinanceInvoiceDetailResponse
        {
            Id = invoiceId, InvoiceNumber = "SP-103", Source = "spiris",
            Amount = 100m, Currency = "SEK", SettlementStatus = "partially_paid",
            PaymentContext = new(true, 40m, 100m, 60m, "SEK")
        };
        using var harness = CreateInvoicesHarness(company, [], detail);
        harness.Navigation.NavigateTo($"/finance/invoices/{invoiceId:D}?companyId={company:D}");
        var page = harness.Context.RenderComponent<InvoicesPage>(p => p.Add(x => x.CompanyId, company).Add(x => x.InvoiceId, invoiceId));
        page.WaitForAssertion(() =>
        {
            var panel = page.Find(".invoice-detail-panel").TextContent;
            Assert.Contains("Spiris", panel);
            Assert.Contains("40", panel);
            Assert.Contains("60", panel);
            Assert.Empty(page.FindAll(".invoice-detail-form, .invoice-accounting-card"));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Historical_sample_provenance_controls_guidance_and_actions_without_using_invoice_number_prefix(bool historical)
    {
        var company = Guid.NewGuid(); var invoice = Guid.NewGuid();
        using var harness = CreateInvoicesHarness(company,
            [new FinanceInvoiceResponse { Id = invoice, InvoiceNumber = "FIX-I-SAMPLE-1", Currency = "SEK", Status = "paid", SettlementStatus = "paid", IsHistoricalTestSample = historical }],
            new FinanceInvoiceDetailResponse { Id = invoice, InvoiceNumber = "FIX-I-SAMPLE-1", Currency = "SEK", Status = "paid", SettlementStatus = "paid", IsHistoricalTestSample = historical },
            isTestCompany: true);
        harness.Navigation.NavigateTo($"/finance/invoices/{invoice:D}?companyId={company:D}");
        var cut = harness.Context.RenderComponent<InvoicesPage>(p => p.Add(x => x.CompanyId, company).Add(x => x.InvoiceId, invoice));
        cut.WaitForElement(".invoice-detail-panel");
        if (historical)
        {
            Assert.Contains("Historical test invoice", cut.Find(".invoice-list").TextContent);
            Assert.Contains("Completed", cut.Find(".historical-invoice-info").TextContent);
            Assert.Contains("No action is needed", cut.Find(".historical-invoice-info").TextContent);
            Assert.Empty(cut.FindAll(".invoice-detail-form, .invoice-accounting-card"));
            Assert.Equal($"/settings/test-company?companyId={company:D}#test-customer-invoices", cut.Find(".historical-invoice-info a").GetAttribute("href"));
        }
        else
        {
            Assert.Empty(cut.FindAll(".historical-invoice-info"));
            Assert.NotNull(cut.Find(".invoice-detail-form"));
            Assert.NotNull(cut.Find(".invoice-accounting-card"));
        }
    }

    [Fact]
    public void Completed_review_panel_explains_no_approval_and_links_to_the_operational_source_invoice()
    {
        var company = Guid.NewGuid(); var invoice = Guid.NewGuid();
        using var harness = CreateInvoiceReviewsHarness(company, [CreateReviewListItem(invoice)], reviewDetail: CreateReviewDetail(invoice, isActionable: false));
        harness.Navigation.NavigateTo($"/finance/reviews?companyId={company:D}");
        var cut = RenderInvoiceReviewsPage(harness, company);
        cut.WaitForElement(".invoice-review-row__primary").Click();
        cut.WaitForAssertion(() => Assert.Contains("does not currently require approval", cut.Find(".invoice-review-detail-panel").TextContent));
        var link = cut.Find(".invoice-review-support-item a");
        Assert.Equal("Open source invoice", link.TextContent);
        var query = HttpUtility.ParseQueryString(new Uri("http://localhost" + link.GetAttribute("href")).Query);
        Assert.Equal(company.ToString(), query["companyId"]); Assert.Equal("operational", query["financeSource"]);
        Assert.Contains($"/finance/invoices/{invoice:D}", link.GetAttribute("href"));
        Assert.Empty(cut.FindAll(".invoice-review-detail-panel__actions button"));
    }

    [Theory]
    [InlineData(true, null, "operational")]
    [InlineData(false, null, "fortnox")]
    [InlineData(true, "fortnox", "fortnox")]
    [InlineData(false, "operational", "operational")]
    public void Invoice_list_and_detail_use_test_company_source_without_overriding_explicit_filters(bool testCompany, string? explicitSource, string expectedSource)
    {
        var company = Guid.NewGuid(); var invoice = Guid.NewGuid(); var requests = new List<Uri>();
        using var harness = CreateInvoicesHarness(company,
            [new FinanceInvoiceResponse { Id = invoice, InvoiceNumber = "LOCAL-TEST-1", CounterpartyName = "Fictional customer", Currency = "SEK", Status = "draft" }],
            new FinanceInvoiceDetailResponse { Id = invoice, InvoiceNumber = "LOCAL-TEST-1", CounterpartyName = "Fictional customer", Currency = "SEK", Status = "draft" },
            isTestCompany: testCompany, configuredSourceFilter: "fortnox", requests: requests);
        harness.Navigation.NavigateTo($"/finance/invoices/{invoice:D}?companyId={company:D}" + (explicitSource is null ? "" : $"&financeSource={explicitSource}"));
        var cut = harness.Context.RenderComponent<InvoicesPage>(p => p.Add(x => x.CompanyId, company).Add(x => x.InvoiceId, invoice));
        cut.WaitForAssertion(() => Assert.Contains("LOCAL-TEST-1", cut.Markup));
        var invoiceReads = requests.Where(x => x.AbsolutePath == $"/internal/companies/{company:D}/finance/invoices" || x.AbsolutePath.EndsWith($"/invoices/{invoice:D}")).ToArray();
        Assert.Equal(2, invoiceReads.Length);
        Assert.All(invoiceReads, uri => Assert.Equal(expectedSource, HttpUtility.ParseQueryString(uri.Query)["source"]));
    }

    [Fact]
    public void Invoice_reviews_route_loads_review_rows_from_finance_api()
    {
        var companyId = Guid.Parse("4c5cfd22-87fd-4214-b579-fc9e7554ab72");
        var invoiceId = Guid.Parse("89d7fe3e-3f44-43cf-b383-8f9b4f24cf4e");
        var review = CreateReviewListItem(invoiceId);

        using var harness = CreateInvoiceReviewsHarness(companyId, [review]);
        harness.Navigation.NavigateTo($"http://localhost/finance/reviews?companyId={companyId:D}");

        var cut = RenderInvoiceReviewsPage(harness, companyId);

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("INV-24051", cut.Markup);
            Assert.Contains("Contoso Supplies", cut.Markup);
            Assert.Contains("15,420.50", cut.Markup);
            Assert.Contains("USD", cut.Markup);
            Assert.Contains("high", cut.Markup);
            Assert.Contains("awaiting approval", cut.Markup);
            Assert.Contains("91%", cut.Markup.Replace(" ", string.Empty));
            Assert.Contains($"limit=200", harness.LastFinanceRequestQuery);
        });
    }

    [Fact]
    public void Invoice_reviews_page_initializes_filters_from_query_parameters_and_requests_matching_data()
    {
        var companyId = Guid.Parse("4c5cfd22-87fd-4214-b579-fc9e7554ab72");

        using var harness = CreateInvoiceReviewsHarness(companyId, [CreateReviewListItem()]);
        harness.Navigation.NavigateTo($"http://localhost/finance/reviews?companyId={companyId:D}&status=pending_approval&supplier=Contoso%20Supplies&riskLevel=high&outcome=request_human_approval");

        var cut = RenderInvoiceReviewsPage(
            harness,
            companyId,
            status: "pending_approval",
            supplier: "Contoso Supplies",
            riskLevel: "high",
            outcome: "request_human_approval");

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("INV-24051", cut.Markup);
            Assert.Contains("status=pending_approval", harness.LastFinanceRequestQuery);
            Assert.Contains("supplier=Contoso%20Supplies", harness.LastFinanceRequestQuery);
            Assert.Contains("riskLevel=high", harness.LastFinanceRequestQuery);
            Assert.Contains("outcome=request_human_approval", harness.LastFinanceRequestQuery);
        });
    }

    [Fact]
    public void Invoice_reviews_page_updates_query_string_when_all_filters_change()
    {
        var companyId = Guid.Parse("4c5cfd22-87fd-4214-b579-fc9e7554ab72");

        using var harness = CreateInvoiceReviewsHarness(companyId, []);
        harness.Navigation.NavigateTo($"http://localhost/finance/reviews?companyId={companyId:D}");

        var cut = RenderInvoiceReviewsPage(harness, companyId);

        cut.WaitForAssertion(() => Assert.Contains("No invoice reviews matched the active filters", cut.Markup));

        cut.FindAll("form.invoice-review-filters select")[0].Change("pending_approval");
        cut.Find("form.invoice-review-filters input").Change("Northwind Labs");
        cut.FindAll("form.invoice-review-filters select")[1].Change("critical");
        cut.FindAll("form.invoice-review-filters select")[2].Change("reject");
        cut.Find("form.invoice-review-filters").Submit();
        cut.WaitForAssertion(() =>
        {
            Assert.Contains($"companyId={companyId:D}", harness.Navigation.Uri);
            Assert.Contains("status=pending_approval", harness.Navigation.Uri);
            Assert.Contains($"supplier={Uri.EscapeDataString("Northwind Labs")}", harness.Navigation.Uri);
            Assert.Contains("riskLevel=critical", harness.Navigation.Uri);
            Assert.Contains("outcome=reject", harness.Navigation.Uri);
        });
    }

    [Fact]
    public void Invoice_reviews_page_shows_loading_state_while_reviews_are_requested()
    {
        var companyId = Guid.Parse("4c5cfd22-87fd-4214-b579-fc9e7554ab72");
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var harness = CreateInvoiceReviewsHarness(
            companyId,
            financeHandler: (_, _) => pending.Task);

        harness.Navigation.NavigateTo($"http://localhost/finance/reviews?companyId={companyId:D}");

        var cut = RenderInvoiceReviewsPage(harness, companyId);

        cut.WaitForAssertion(() => Assert.Contains("Loading invoice reviews", cut.Markup));

        pending.SetResult(CreateJsonResponse<IReadOnlyList<FinanceInvoiceReviewListItemResponse>>([]));

        cut.WaitForAssertion(() => Assert.Contains("No invoice reviews matched the active filters", cut.Markup));
    }

    [Fact]
    public void Invoice_reviews_page_surfaces_api_errors()
    {
        var companyId = Guid.Parse("4c5cfd22-87fd-4214-b579-fc9e7554ab72");

        using var harness = CreateInvoiceReviewsHarness(
            companyId,
            financeHandler: (_, _) => Task.FromResult(CreateProblemResponse(HttpStatusCode.BadGateway, "Finance review feed failed.")));

        harness.Navigation.NavigateTo($"http://localhost/finance/reviews?companyId={companyId:D}");

        var cut = RenderInvoiceReviewsPage(harness, companyId);

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Invoice reviews are unavailable", cut.Markup);
            Assert.Contains("Finance review feed failed.", cut.Markup);
        });
    }

    [Fact]
    public void Invoice_reviews_page_builds_detail_row_links_that_preserve_current_filters()
    {
        var companyId = Guid.Parse("4c5cfd22-87fd-4214-b579-fc9e7554ab72");
        var invoiceId = Guid.Parse("89d7fe3e-3f44-43cf-b383-8f9b4f24cf4e");

        using var harness = CreateInvoiceReviewsHarness(
            companyId,
            [CreateReviewListItem(invoiceId)],
            reviewDetail: CreateReviewDetail(invoiceId));
        harness.Navigation.NavigateTo($"http://localhost/finance/reviews?companyId={companyId:D}&status=pending_approval&supplier=Contoso%20Supplies&riskLevel=high&outcome=request_human_approval");

        var cut = RenderInvoiceReviewsPage(
            harness,
            companyId,
            status: "pending_approval",
            supplier: "Contoso Supplies",
            riskLevel: "high",
            outcome: "request_human_approval");

        cut.WaitForAssertion(() =>
        {
            cut.Find(".invoice-review-row__primary").Click();
        });
        cut.WaitForAssertion(() =>
        {
            var href = cut.FindAll("a").Single(link => link.TextContent.Trim() == "View full details").GetAttribute("href");
            var uri = new Uri("http://localhost" + href);
            Assert.Equal($"/finance/reviews/{invoiceId:D}", uri.AbsolutePath);
            AssertReviewQuery(uri.Query, companyId);
        });
    }

    [Fact]
    public void Invoice_review_detail_page_renders_recommendation_result_and_related_links()
    {
        var companyId = Guid.Parse("4c5cfd22-87fd-4214-b579-fc9e7554ab72");
        var invoiceId = Guid.Parse("89d7fe3e-3f44-43cf-b383-8f9b4f24cf4e");
        var relatedApprovalId = Guid.Parse("7edb1408-42d4-4a79-9aa2-3a2d2c84da3f");
        var detail = CreateReviewDetail(invoiceId, relatedApprovalId: relatedApprovalId);

        using var harness = CreateInvoiceReviewDetailHarness(companyId, invoiceId, detail);
        harness.Navigation.NavigateTo($"http://localhost/finance/reviews/{invoiceId:D}?companyId={companyId:D}&status=pending_approval&supplier=Contoso%20Supplies&riskLevel=high&outcome=request_human_approval");

        var cut = RenderInvoiceReviewDetailPage(
            harness,
            companyId,
            invoiceId,
            status: "pending_approval",
            supplier: "Contoso Supplies",
            riskLevel: "high",
            outcome: "request_human_approval");

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Finance review summary.", cut.Markup);
            Assert.Contains("request human approval", cut.Markup);
            Assert.Contains("91%", cut.Markup.Replace(" ", string.Empty));
            Assert.Contains("Open source invoice", cut.Markup);
            Assert.Contains("Open related approval", cut.Markup);
            Assert.Contains("Back to review list", cut.Markup);
            Assert.Contains($"/finance/invoices/{invoiceId:D}?companyId={companyId:D}", cut.Markup);
            var approval = cut.FindAll("a").Single(x => x.TextContent.Trim() == "Open related approval").GetAttribute("href");
            var query = HttpUtility.ParseQueryString(new Uri("http://localhost" + approval).Query);
            Assert.Equal(companyId.ToString(), query["companyId"]); Assert.Equal(relatedApprovalId.ToString(), query["itemId"]);
            Assert.NotNull(FinanceJourneyRoutes.Normalize(query["recordReturnUrl"], companyId));
            var back = cut.FindAll("a").Single(x => x.TextContent.Trim() == "Back to review list").GetAttribute("href");
            var uri = new Uri("http://localhost" + back); Assert.Equal("/finance/reviews", uri.AbsolutePath); AssertReviewQuery(uri.Query, companyId);
        });
    }

    private static void AssertReviewQuery(string queryString, Guid company)
    {
        var query = HttpUtility.ParseQueryString(queryString);
        Assert.Equal(company.ToString(), query["companyId"]); Assert.Equal("pending_approval", query["status"]);
        Assert.Equal("Contoso Supplies", query["supplier"]); Assert.Equal("high", query["riskLevel"]); Assert.Equal("request_human_approval", query["outcome"]);
    }

    [Fact]
    public void Invoice_review_detail_page_hides_related_approval_link_when_not_available()
    {
        var companyId = Guid.Parse("4c5cfd22-87fd-4214-b579-fc9e7554ab72");
        var invoiceId = Guid.Parse("89d7fe3e-3f44-43cf-b383-8f9b4f24cf4e");
        var detail = CreateReviewDetail(invoiceId, relatedApprovalId: null);

        using var harness = CreateInvoiceReviewDetailHarness(companyId, invoiceId, detail);
        harness.Navigation.NavigateTo($"http://localhost/finance/reviews/{invoiceId:D}?companyId={companyId:D}");

        var cut = RenderInvoiceReviewDetailPage(harness, companyId, invoiceId);

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Open source invoice", cut.Markup);
            Assert.DoesNotContain("Open related approval", cut.Markup);
        });
    }

    [Fact]
    public void Invoice_review_detail_page_hides_actions_when_review_is_not_actionable()
    {
        var companyId = Guid.Parse("4c5cfd22-87fd-4214-b579-fc9e7554ab72");
        var invoiceId = Guid.Parse("89d7fe3e-3f44-43cf-b383-8f9b4f24cf4e");
        var detail = CreateReviewDetail(invoiceId, isActionable: false);

        using var harness = CreateInvoiceReviewDetailHarness(companyId, invoiceId, detail);
        harness.Navigation.NavigateTo($"http://localhost/finance/reviews/{invoiceId:D}?companyId={companyId:D}");

        var cut = RenderInvoiceReviewDetailPage(harness, companyId, invoiceId);

        cut.WaitForAssertion(() =>
        {
            Assert.DoesNotContain("Approve", cut.Markup);
            Assert.DoesNotContain("Reject", cut.Markup);
            Assert.DoesNotContain("Send for follow-up", cut.Markup);
        });
    }

    [Fact]
    public void Invoice_review_detail_page_shows_loading_state_while_detail_is_requested()
    {
        var companyId = Guid.Parse("4c5cfd22-87fd-4214-b579-fc9e7554ab72");
        var invoiceId = Guid.Parse("89d7fe3e-3f44-43cf-b383-8f9b4f24cf4e");
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var harness = CreateInvoiceReviewDetailHarness(
            companyId,
            invoiceId,
            financeHandler: (_, _) => pending.Task);

        harness.Navigation.NavigateTo($"http://localhost/finance/reviews/{invoiceId:D}?companyId={companyId:D}");

        var cut = RenderInvoiceReviewDetailPage(harness, companyId, invoiceId);

        cut.WaitForAssertion(() => Assert.Contains("Loading invoice review", cut.Markup));

        pending.SetResult(CreateJsonResponse(CreateReviewDetail(invoiceId)));

        cut.WaitForAssertion(() => Assert.Contains("Finance review summary.", cut.Markup));
    }

    [Fact]
    public void Invoice_review_detail_page_shows_empty_state_when_no_review_result_exists()
    {
        var companyId = Guid.Parse("4c5cfd22-87fd-4214-b579-fc9e7554ab72");
        var invoiceId = Guid.Parse("89d7fe3e-3f44-43cf-b383-8f9b4f24cf4e");

        using var harness = CreateInvoiceReviewDetailHarness(
            companyId,
            invoiceId,
            financeHandler: (_, _) => Task.FromResult(CreateNotFoundResponse()));

        harness.Navigation.NavigateTo($"http://localhost/finance/reviews/{invoiceId:D}?companyId={companyId:D}");

        var cut = RenderInvoiceReviewDetailPage(harness, companyId, invoiceId);

        cut.WaitForAssertion(() => Assert.Contains("No review result available", cut.Markup));
    }

    [Fact]
    public void Invoice_review_detail_page_surfaces_api_errors()
    {
        var companyId = Guid.Parse("4c5cfd22-87fd-4214-b579-fc9e7554ab72");
        var invoiceId = Guid.Parse("89d7fe3e-3f44-43cf-b383-8f9b4f24cf4e");

        using var harness = CreateInvoiceReviewDetailHarness(
            companyId,
            invoiceId,
            financeHandler: (_, _) => Task.FromResult(CreateProblemResponse(HttpStatusCode.BadGateway, "Invoice review lookup failed.")));

        harness.Navigation.NavigateTo($"http://localhost/finance/reviews/{invoiceId:D}?companyId={companyId:D}");

        var cut = RenderInvoiceReviewDetailPage(harness, companyId, invoiceId);

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Invoice review unavailable", cut.Markup);
            Assert.Contains("Invoice review lookup failed.", cut.Markup);
        });
    }

    [Fact]
    public void Invoices_page_renders_recommendation_details_workflow_history_and_deep_links()
    {
        var companyId = Guid.Parse("4c5cfd22-87fd-4214-b579-fc9e7554ab72");
        var invoiceId = Guid.Parse("89d7fe3e-3f44-43cf-b383-8f9b4f24cf4e");
        var approvalId = Guid.Parse("7edb1408-42d4-4a79-9aa2-3a2d2c84da3f");
        var auditId = Guid.Parse("db84057d-2d39-4322-8f57-bf0687cc748e");

        using var harness = CreateInvoicesHarness(
            companyId,
            [new FinanceInvoiceResponse
            {
                Id = invoiceId,
                CounterpartyId = Guid.NewGuid(),
                CounterpartyName = "Contoso Supplies",
                InvoiceNumber = "INV-24051",
                IssuedUtc = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
                DueUtc = new DateTime(2026, 4, 30, 0, 0, 0, DateTimeKind.Utc),
                Amount = 15420.50m,
                Currency = "USD",
                Status = "approved",
                PostingStatus = "booked",
                SettlementStatus = "unpaid",
                DueStatus = "overdue",
                DocumentKind = "invoice",
                ProviderStatus = "booked=true;cancelled=false;fullyPaid=false;credit=false;balance=15420.5"
            }],
            new FinanceInvoiceDetailResponse
            {
                Id = invoiceId,
                CounterpartyId = Guid.NewGuid(),
                CounterpartyName = "Contoso Supplies",
                InvoiceNumber = "INV-24051",
                IssuedUtc = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
                DueUtc = new DateTime(2026, 4, 30, 0, 0, 0, DateTimeKind.Utc),
                Amount = 15420.50m,
                Currency = "USD",
                Status = "approved",
                PostingStatus = "booked",
                SettlementStatus = "unpaid",
                DueStatus = "overdue",
                DocumentKind = "invoice",
                ProviderStatus = "booked=true;cancelled=false;fullyPaid=false;credit=false;balance=15420.5",
                RecommendationDetails = new FinanceInvoiceRecommendationDetailsResponse
                {
                    Classification = "overdue_invoice",
                    Risk = "high",
                    RationaleSummary = "Payment terms and due date require finance review.",
                    Confidence = 0.88m,
                    RecommendedAction = "request_human_approval",
                    CurrentWorkflowStatus = "awaiting_approval"
                },
                WorkflowHistory =
                [
                    new FinanceInvoiceWorkflowHistoryItemResponse
                    {
                        EventId = "tool-1",
                        EventType = "Tool event",
                        ActorOrSourceDisplayName = "System",
                        OccurredAtUtc = new DateTime(2026, 4, 16, 9, 0, 0, DateTimeKind.Utc),
                        RelatedAuditId = auditId
                    },
                    new FinanceInvoiceWorkflowHistoryItemResponse
                    {
                        EventId = "approval-1",
                        EventType = "Approval",
                        ActorOrSourceDisplayName = "User finance-approver",
                        OccurredAtUtc = new DateTime(2026, 4, 16, 8, 45, 0, DateTimeKind.Utc),
                        RelatedApprovalId = approvalId
                    }
                ],
                Permissions = new FinanceActionPermissionsResponse(),
                LinkedDocument = new FinanceLinkedDocumentAccessResponse { AccessState = "none", Message = "No linked document is attached." }
            });

        harness.Navigation.NavigateTo($"http://localhost/finance/invoices/{invoiceId:D}?companyId={companyId:D}");
        var cut = harness.Context.RenderComponent<InvoicesPage>(parameters => parameters
            .Add(x => x.CompanyId, companyId)
            .Add(x => x.InvoiceId, invoiceId));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("INV-24051", cut.Markup);
            Assert.Contains("Contoso Supplies", cut.Markup);
            Assert.Contains("Overdue", cut.Markup);
            Assert.Contains("Document type", cut.Markup);
            Assert.Contains("Invoice", cut.Markup);
            Assert.Contains("Approval status", cut.Markup);
            Assert.Contains("Accounting", cut.Markup);
        });
    }

    private static IRenderedComponent<InvoiceReviewsPage> RenderInvoiceReviewsPage(
        InvoiceReviewsHarness harness,
        Guid companyId,
        string? status = null,
        string? supplier = null,
        string? riskLevel = null,
        string? outcome = null) =>
        RenderInvoiceReviewsPageCore(harness, companyId, status, supplier, riskLevel, outcome);

    private static IRenderedComponent<InvoiceReviewDetailPage> RenderInvoiceReviewDetailPage(
        InvoiceReviewDetailHarness harness,
        Guid companyId,
        Guid invoiceId,
        string? status = null,
        string? supplier = null,
        string? riskLevel = null,
        string? outcome = null) =>
        RenderInvoiceReviewDetailPageCore(harness, companyId, invoiceId, status, supplier, riskLevel, outcome);

    private static IRenderedComponent<InvoiceReviewsPage> RenderInvoiceReviewsPageCore(
        InvoiceReviewsHarness harness, Guid companyId, string? status, string? supplier, string? riskLevel, string? outcome)
    {
        harness.Navigation.NavigateTo(BuildReviewPath("/finance/reviews", companyId, status, supplier, riskLevel, outcome));
        return harness.Context.RenderComponent<InvoiceReviewsPage>();
    }

    private static IRenderedComponent<InvoiceReviewDetailPage> RenderInvoiceReviewDetailPageCore(
        InvoiceReviewDetailHarness harness, Guid companyId, Guid invoiceId, string? status, string? supplier, string? riskLevel, string? outcome)
    {
        harness.Navigation.NavigateTo(BuildReviewPath($"/finance/reviews/{invoiceId:D}", companyId, status, supplier, riskLevel, outcome));
        return harness.Context.RenderComponent<InvoiceReviewDetailPage>(parameters => parameters.Add(x => x.InvoiceId, invoiceId));
    }

    private static string BuildReviewPath(string path, Guid companyId, string? status, string? supplier, string? riskLevel, string? outcome)
    {
        var values = new List<KeyValuePair<string, string?>>
        {
            new("companyId", companyId.ToString("D")), new("status", status), new("supplier", supplier),
            new("riskLevel", riskLevel), new("outcome", outcome)
        };

        return $"{path}?{string.Join("&", values.Where(value => !string.IsNullOrWhiteSpace(value.Value)).Select(value => $"{value.Key}={Uri.EscapeDataString(value.Value!)}"))}";
    }

    private static InvoiceReviewsHarness CreateInvoiceReviewsHarness(
        Guid companyId,
        IReadOnlyList<FinanceInvoiceReviewListItemResponse>? reviews = null,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? financeHandler = null,
        string membershipRole = "owner",
        FinanceInvoiceReviewDetailResponse? reviewDetail = null)
    {
        var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var financeRequests = new List<Uri>();

        context.Services.AddSingleton(new FinanceAccessResolver());
        context.Services.AddSingleton(new OnboardingApiClient(new HttpClient(new AsyncStubHttpMessageHandler((request, _) =>
        {
            return Task.FromResult(request.RequestUri?.AbsolutePath switch
            {
                "/api/auth/me" => CreateJsonResponse(CreateCurrentUserContext(companyId, membershipRole)),
                _ => CreateNotFoundResponse()
            });
        })) { BaseAddress = new Uri("http://localhost/") }));

        context.Services.AddSingleton(new FinanceApiClient(new HttpClient(new AsyncStubHttpMessageHandler((request, cancellationToken) =>
        {
            if (request.RequestUri?.AbsolutePath == $"/internal/companies/{companyId:D}/finance/reviews")
            {
                financeRequests.Add(request.RequestUri);
                if (financeHandler is not null)
                {
                    return financeHandler(request, cancellationToken);
                }

                return Task.FromResult(CreateJsonResponse<IReadOnlyList<FinanceInvoiceReviewListItemResponse>>(reviews ?? []));
            }

            if (request.Method == HttpMethod.Get &&
                reviewDetail is not null &&
                request.RequestUri?.AbsolutePath == $"/internal/companies/{companyId:D}/finance/reviews/{reviewDetail.Id:D}")
            {
                return Task.FromResult(CreateJsonResponse(reviewDetail));
            }

            return Task.FromResult(CreateNotFoundResponse());
        })) { BaseAddress = new Uri("http://localhost/") }));

        return new InvoiceReviewsHarness(context, context.Services.GetRequiredService<FakeNavigationManager>(), financeRequests);
    }

    private static InvoiceReviewDetailHarness CreateInvoiceReviewDetailHarness(
        Guid companyId,
        Guid invoiceId,
        FinanceInvoiceReviewDetailResponse? detail = null,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? financeHandler = null,
        string membershipRole = "owner")
    {
        var context = new TestContext().AddVirtualCompanyWebPresentationServices();

        context.Services.AddSingleton(new AgentWorkApiClient(new CompanyApiTransport(new HttpClient(new AsyncStubHttpMessageHandler((request, _) => Task.FromResult(CreateNotFoundResponse()))) { BaseAddress = new Uri("http://localhost/") })));
        context.Services.AddSingleton(new ApprovalApiClient(new HttpClient(new AsyncStubHttpMessageHandler((request, _) =>
        {
            if (detail?.RelatedApprovalId is not Guid approvalId ||
                request.RequestUri?.AbsolutePath != $"/api/companies/{companyId:D}/approvals/{approvalId:D}")
                return Task.FromResult(CreateNotFoundResponse());

            return Task.FromResult(CreateJsonResponse(new
            {
                id = approvalId, companyId, status = "pending", targetEntityType = "task", approvalType = "invoice_review",
                targetEntityId = Guid.NewGuid(), thresholdContext = new { invoiceId },
                review = new { canDecide = false }
            }));
        })) { BaseAddress = new Uri("http://localhost/") }));
        context.Services.AddSingleton(new FinanceAccessResolver());
        context.Services.AddSingleton(new OnboardingApiClient(new HttpClient(new AsyncStubHttpMessageHandler((request, _) =>
        {
            return Task.FromResult(request.RequestUri?.AbsolutePath switch
            {
                "/api/auth/me" => CreateJsonResponse(CreateCurrentUserContext(companyId, membershipRole)),
                _ => CreateNotFoundResponse()
            });
        })) { BaseAddress = new Uri("http://localhost/") }));

        context.Services.AddSingleton(new FinanceApiClient(new HttpClient(new AsyncStubHttpMessageHandler((request, cancellationToken) =>
        {
            if (request.Method == HttpMethod.Get &&
                request.RequestUri?.AbsolutePath == $"/internal/companies/{companyId:D}/finance/reviews/{invoiceId:D}")
            {
                if (financeHandler is not null)
                {
                    return financeHandler(request, cancellationToken);
                }

                return Task.FromResult(CreateJsonResponse(detail ?? CreateReviewDetail(invoiceId)));
            }

            return Task.FromResult(CreateNotFoundResponse());
        })) { BaseAddress = new Uri("http://localhost/") }));

        return new InvoiceReviewDetailHarness(context, context.Services.GetRequiredService<FakeNavigationManager>());
    }

    private static InvoiceReviewDetailHarness CreateInvoicesHarness(
        Guid companyId,
        IReadOnlyList<FinanceInvoiceResponse> invoices,
        FinanceInvoiceDetailResponse detail,
        string membershipRole = "owner", bool isTestCompany = false, string? configuredSourceFilter = null, List<Uri>? requests = null)
    {
        var context = new TestContext().AddVirtualCompanyWebPresentationServices();

        context.Services.AddSingleton(new FinanceAccessResolver());
        context.Services.AddSingleton(new OnboardingApiClient(new HttpClient(new AsyncStubHttpMessageHandler((request, _) =>
        {
            return Task.FromResult(request.RequestUri?.AbsolutePath switch
            {
                "/api/auth/me" => CreateJsonResponse(CreateCurrentUserContext(companyId, membershipRole, isTestCompany)),
                _ => CreateNotFoundResponse()
            });
        })) { BaseAddress = new Uri("http://localhost/") }));

        context.Services.AddSingleton(new FinanceApiClient(new HttpClient(new AsyncStubHttpMessageHandler((request, _) =>
        {
            requests?.Add(request.RequestUri!);
            if (request.Method == HttpMethod.Get &&
                request.RequestUri?.AbsolutePath == $"/internal/companies/{companyId:D}/finance/invoices")
            {
                return Task.FromResult(CreateJsonResponse<IReadOnlyList<FinanceInvoiceResponse>>(invoices));
            }

            if (request.Method == HttpMethod.Get &&
                request.RequestUri?.AbsolutePath == $"/internal/companies/{companyId:D}/finance/invoices/{detail.Id:D}")
            {
                return Task.FromResult(CreateJsonResponse(detail));
            }

            return Task.FromResult(CreateNotFoundResponse());
        })) { BaseAddress = new Uri("http://localhost/") }, financeDataSourceFilter: configuredSourceFilter));

        return new InvoiceReviewDetailHarness(context, context.Services.GetRequiredService<FakeNavigationManager>());
    }

    private static FinanceInvoiceReviewListItemResponse CreateReviewListItem(Guid? invoiceId = null) =>
        new()
        {
            Id = invoiceId ?? Guid.Parse("89d7fe3e-3f44-43cf-b383-8f9b4f24cf4e"),
            InvoiceNumber = "INV-24051",
            SupplierName = "Contoso Supplies",
            Amount = 15420.50m,
            Currency = "USD",
            Status = "pending_approval",
            RiskLevel = "high",
            RecommendationStatus = "awaiting_approval",
            RecommendationOutcome = "request_human_approval",
            Confidence = 0.91m,
            LastUpdatedUtc = new DateTime(2026, 4, 16, 12, 30, 0, DateTimeKind.Utc)
        };

    private static FinanceInvoiceReviewDetailResponse CreateReviewDetail(Guid invoiceId, bool isActionable = true, Guid? relatedApprovalId = null) =>
        new()
        {
            Id = invoiceId,
            InvoiceNumber = "INV-24051",
            SupplierName = "Contoso Supplies",
            Amount = 15420.50m,
            Currency = "USD",
            Status = isActionable ? "pending_approval" : "open",
            RiskLevel = "high",
            RecommendationStatus = isActionable ? "awaiting_approval" : "completed",
            RecommendationSummary = "Finance review summary.",
            RecommendedAction = isActionable ? "request_human_approval" : "no_action",
            Confidence = 0.91m,
            LastUpdatedUtc = new DateTime(2026, 4, 16, 12, 30, 0, DateTimeKind.Utc),
            SourceInvoiceId = invoiceId,
            RelatedApprovalId = relatedApprovalId,
            Actions = new FinanceInvoiceReviewActionAvailabilityResponse
            {
                IsActionable = isActionable,
                CanApprove = isActionable,
                CanReject = isActionable,
                CanSendForFollowUp = isActionable
            }
        };

    private static CurrentUserContextViewModel CreateCurrentUserContext(Guid companyId, string membershipRole, bool isTestCompany = false) =>
        new()
        {
            Memberships =
            [
                new CompanyMembershipViewModel
                {
                    MembershipId = Guid.NewGuid(),
                    CompanyId = companyId,
                    CompanyName = "Contoso Finance",
                    MembershipRole = membershipRole,
                    Status = "active", IsTestCompany = isTestCompany
                }
            ],
            ActiveCompany = new ResolvedCompanyContextViewModel
            {
                MembershipId = Guid.NewGuid(),
                CompanyId = companyId,
                CompanyName = "Contoso Finance",
                MembershipRole = membershipRole,
                Status = "active"
            }
        };

    private static HttpResponseMessage CreateJsonResponse<T>(T payload) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(payload)
        };

    private static HttpResponseMessage CreateProblemResponse(HttpStatusCode statusCode, string detail) =>
        new(statusCode)
        {
            Content = JsonContent.Create(new { title = "Finance request failed.", detail })
        };

    private static HttpResponseMessage CreateNotFoundResponse() =>
        new(HttpStatusCode.NotFound)
        {
            Content = JsonContent.Create(new { title = "Not found", detail = "Not found." })
        };

    private sealed class InvoiceReviewsHarness : IDisposable
    {
        public InvoiceReviewsHarness(TestContext context, FakeNavigationManager navigation, IReadOnlyList<Uri> financeRequests)
        {
            Context = context;
            Navigation = navigation;
            FinanceRequests = financeRequests;
        }

        public TestContext Context { get; }
        public FakeNavigationManager Navigation { get; }
        public IReadOnlyList<Uri> FinanceRequests { get; }
        public string LastFinanceRequestQuery => FinanceRequests.LastOrDefault()?.Query ?? string.Empty;

        public void Dispose() => Context.Dispose();
    }

    private sealed class InvoiceReviewDetailHarness : IDisposable
    {
        public InvoiceReviewDetailHarness(TestContext context, FakeNavigationManager navigation)
        {
            Context = context;
            Navigation = navigation;
        }

        public TestContext Context { get; }
        public FakeNavigationManager Navigation { get; }

        public void Dispose() => Context.Dispose();
    }

    private sealed class AsyncStubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public AsyncStubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _handler(request, cancellationToken);
    }
}
