using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Pages.Finance;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class CustomerInvoiceDraftWorkflowTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Draft_approval_stays_on_the_record_and_requires_the_saved_calculation(bool matchingCalculation)
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        using var handler = new DraftHandler(matchingCalculation);
        using var client = new HttpClient(handler, disposeHandler: false) { BaseAddress = new("http://localhost/") };
        context.Services.AddSingleton(new FinanceAccessResolver());
        context.Services.AddSingleton(new OnboardingApiClient(client));
        context.Services.AddSingleton(new FinanceApiClient(client));
        context.Services.AddSingleton(new ApprovalApiClient(client));
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo($"/finance/invoices/drafts/{handler.DraftId:D}?companyId={handler.CompanyId:D}");
        var location = navigation.Uri;
        var page = context.RenderComponent<InvoiceDraftPage>(parameters => parameters
            .Add(x => x.CompanyId, handler.CompanyId).Add(x => x.DraftId, handler.DraftId));

        if (!matchingCalculation)
        {
            page.WaitForElement(".inline-finance-approval [role='alert']");
            Assert.Empty(page.FindAll(".vc-decision-actions"));
            Assert.Empty(handler.Decisions);
            return;
        }

        page.WaitForElement(".vc-decision-actions .btn-primary").Click();
        page.WaitForAssertion(() =>
        {
            Assert.Contains("Approval", page.Find(".native-draft-steps [aria-current=step]").TextContent);
            Assert.Contains("Approved", page.Find(".approval-summary").TextContent);
            Assert.False(page.FindAll(".native-draft-steps button")[4].HasAttribute("disabled"));
        });
        Assert.Equal(location, navigation.Uri);
        Assert.Equal(handler.ApprovalId, Assert.Single(handler.Decisions).ApprovalId);
        Assert.Equal(0, handler.IssueRequests);
    }

    private sealed class DraftHandler(bool matchingCalculation) : HttpMessageHandler
    {
        public Guid CompanyId { get; } = Guid.NewGuid();
        public Guid DraftId { get; } = Guid.NewGuid();
        public Guid ApprovalId { get; } = Guid.NewGuid();
        private readonly Guid _stepId = Guid.NewGuid();
        public List<ApprovalDecisionRequest> Decisions { get; } = [];
        public int IssueRequests { get; private set; }
        private string Status => Decisions.Count == 0 ? "pending" : "approved";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            var approval = $"/api/companies/{CompanyId:D}/approvals/{ApprovalId:D}";
            var draft = $"/internal/companies/{CompanyId:D}/finance/accounting/customer-invoice-drafts/{DraftId:D}";
            if (request.Method == HttpMethod.Post && path == approval + "/decisions")
            {
                Decisions.Add((await request.Content!.ReadFromJsonAsync<ApprovalDecisionRequest>(token))!);
                return Json(new { approval = Review() });
            }
            if (request.Method == HttpMethod.Post && path == draft + "/issue") IssueRequests++;
            if (path == "/api/auth/me")
            {
                var member = new { CompanyId, companyName = "Sample", membershipRole = "owner", membershipId = Guid.NewGuid(), status = "active" };
                return Json(new { memberships = new[] { member }, activeCompany = member });
            }
            if (path == approval) return Json(Review());
            if (path == draft + "/readiness") return Json(new { isAllowed = Status == "approved" });
            if (path == draft)
                return Json(new
                {
                    id = DraftId, CompanyId, status = "awaiting_approval", currency = "SEK", version = 3,
                    issueDate = "2026-12-14", dueDate = "2027-01-13", resultHash = "saved",
                    totals = new { netTotal = 100, grossTotal = 125, taxTotal = 25 },
                    evidence = Array.Empty<object>(), lines = Array.Empty<object>(),
                    blockers = Array.Empty<object>(), warnings = Array.Empty<object>(),
                    approval = new { id = ApprovalId, Status, isCurrent = true, draftVersion = 3, resultHash = "saved" }
                });
            if (path.EndsWith("/setup-status", StringComparison.Ordinal))
                return Json(new { });
            return Json(Array.Empty<object>());
        }

        private object Review() => new
        {
            id = ApprovalId, CompanyId, Status, targetEntityType = "customer_invoice_draft",
            approvalType = "customer_invoice_issue", targetEntityId = DraftId,
            thresholdContext = new { sourceVersion = "3", resultHash = matchingCalculation ? "saved" : "different" },
            currentStep = new { id = _stepId }, review = new { canDecide = Status == "pending", token = "review-token" }
        };

        private static HttpResponseMessage Json(object value) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }
}
