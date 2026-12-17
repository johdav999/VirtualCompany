using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Pages.Finance;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class RecurringScheduleDeepLinkTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_recurring_link_loads_the_exact_company_schedule_without_a_fallback(bool belongsToCompany)
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var company = Guid.NewGuid();
        var target = Guid.NewGuid();
        var listed = Guid.NewGuid();
        var companyMembership = new CurrentUserContextViewModel
        {
            ActiveCompany = new() { CompanyId = company, CompanyName = "Company", MembershipRole = "owner", Status = "active" },
            Memberships = [new() { CompanyId = company, CompanyName = "Company", MembershipRole = "owner", Status = "active" }]
        };
        var detailCompany = belongsToCompany ? company : Guid.NewGuid();
        var previewPaths = new List<string>();
        var targetReads = new List<string>();
        var api = new HttpClient(new Stub(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/auth/me") return Reply(companyMembership);
            Assert.True(path.StartsWith($"/internal/companies/{company:D}/finance/", StringComparison.Ordinal) ||
                path.StartsWith($"/api/companies/{company:D}/finance/", StringComparison.Ordinal), path);
            if (path.EndsWith("/customer-invoice-schedules", StringComparison.Ordinal))
                return Reply(new { Items = new[] { Schedule(listed, company, "Listed schedule") } });
            if (path.EndsWith($"/customer-invoice-schedules/{target:D}", StringComparison.Ordinal))
            {
                targetReads.Add(path);
                return Reply(Schedule(target, detailCompany, "Linked schedule"));
            }
            if (path.EndsWith("/preview", StringComparison.Ordinal))
            {
                previewPaths.Add(path);
                return Reply(new { ScheduleId = target, Occurrences = Array.Empty<object>() });
            }
            return Reply(new { Items = Array.Empty<object>() });
        })) { BaseAddress = new("http://localhost/") };
        context.Services.AddSingleton(new FinanceApiClient(new CompanyApiTransport(api)));
        context.Services.AddSingleton(new OnboardingApiClient(api));
        context.Services.AddSingleton<FinanceAccessResolver>();
        context.Services.GetRequiredService<NavigationManager>()
            .NavigateTo($"/finance/receivables?companyId={company:D}&view=recurring&scheduleId={target:D}");

        var page = context.RenderComponent<ReceivablesPage>(parameters => parameters.Add(item => item.CompanyId, company));

        page.WaitForAssertion(() =>
        {
            Assert.Single(targetReads);
            var details = page.Find("aside.receivables-card");
            Assert.DoesNotContain("Listed schedule", details.TextContent);
            if (belongsToCompany)
            {
                Assert.Contains("Linked schedule", details.TextContent);
                Assert.Empty(page.FindAll(".receivables-kpis"));
                Assert.NotEmpty(page.FindAll("aside.receivables-card details.record-details:not([open])"));
                Assert.EndsWith($"/{target:D}/preview", Assert.Single(previewPaths), StringComparison.Ordinal);
            }
            else
            {
                Assert.DoesNotContain("Linked schedule", details.TextContent);
                Assert.Contains("unavailable", page.Find(".alert-danger").TextContent, StringComparison.OrdinalIgnoreCase);
                Assert.Empty(previewPaths);
            }
        });
    }

    [Theory]
    [InlineData("owner", true)]
    [InlineData("accountant", false)]
    public void Collections_keep_the_visible_invoice_and_its_actions_together(string role, bool canEdit)
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var company = Guid.NewGuid();
        var customer = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var membership = new CurrentUserContextViewModel
        {
            ActiveCompany = new() { CompanyId = company, CompanyName = "Company", MembershipRole = role, Status = "active" },
            Memberships = [new() { CompanyId = company, CompanyName = "Company", MembershipRole = role, Status = "active" }]
        };
        object Item(Guid id, string number, int days) => new
        {
            InvoiceId = id, CustomerId = customer, CustomerName = "Customer", InvoiceNumber = number,
            IssuedDate = new DateOnly(2026, 9, 15), DueDate = new DateOnly(2026, 10, 15),
            DaysOverdue = days, OpenAmount = 100m, Currency = "SEK", RecommendedAction = "Review",
            EvidenceCitations = Array.Empty<string>()
        };
        var api = new HttpClient(new Stub(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/auth/me") return Reply(membership);
            Assert.Contains($"/companies/{company:D}/finance/", path, StringComparison.Ordinal);
            if (path.EndsWith("/receivables/aging", StringComparison.Ordinal))
                return Reply(new { Currency = "SEK", Items = new[] { Item(first, "INV-A", 15), Item(second, "INV-B", 1) } });
            Assert.DoesNotContain("customer-invoice-schedules", path, StringComparison.Ordinal);
            return Reply(new { Items = Array.Empty<object>() });
        })) { BaseAddress = new("http://localhost/") };
        context.Services.AddSingleton(new FinanceApiClient(new CompanyApiTransport(api)));
        context.Services.AddSingleton(new OnboardingApiClient(api));
        context.Services.AddSingleton<FinanceAccessResolver>();
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo($"/finance/receivables?companyId={company:D}&view=collections");
        var page = context.RenderComponent<ReceivablesPage>(parameters => parameters.Add(item => item.CompanyId, company));

        page.WaitForAssertion(() => Assert.Contains("INV-A", page.Find(".collections-summary").TextContent));
        Assert.All(page.FindAll(".collections-actions button"), button => Assert.Equal(!canEdit, button.HasAttribute("disabled")));
        if (canEdit)
        {
            page.Find(".collections-actions button:last-child").Click();
            Assert.NotNull(page.Find(".inline-action-form"));
        }
        page.Find(".collections-filter input").Input("INV-B");
        Assert.Contains("INV-B", page.Find(".collections-summary").TextContent);
        Assert.Empty(page.FindAll(".inline-action-form"));
        Assert.Contains(second.ToString("D"), page.Find(".collections-summary a").GetAttribute("href"));
        Assert.NotEmpty(page.FindAll(".collections-summary details:not([open])"));
        page.Find(".collections-filter input").Input("no match");
        Assert.Empty(page.FindAll(".collections-summary"));
        Assert.EndsWith("&view=collections", navigation.Uri, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reminder_review_requires_the_current_invoice_and_matching_source(bool matches)
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var company = Guid.NewGuid();
        var invoice = Guid.NewGuid();
        var customer = Guid.NewGuid();
        var reminder = Guid.NewGuid();
        var approval = Guid.NewGuid();
        var membership = new CurrentUserContextViewModel
        {
            ActiveCompany = new() { CompanyId = company, CompanyName = "Company", MembershipRole = "owner", Status = "active" },
            Memberships = [new() { CompanyId = company, CompanyName = "Company", MembershipRole = "owner", Status = "active" }]
        };
        var api = new HttpClient(new Stub(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/auth/me") return Reply(membership);
            Assert.Contains($"/companies/{company:D}/", path, StringComparison.Ordinal);
            if (path.EndsWith($"/customer-invoices/{invoice:D}/reminders", StringComparison.Ordinal))
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                return Reply(new
                {
                    Id = reminder, InvoiceId = invoice, CustomerId = customer, ApprovalRequestId = approval,
                    SourceHash = "current", Currency = "SEK", PreparedOpenAmount = 100m, Subject = "Reminder",
                    RecipientEmail = "customer@example.test", Body = "Reminder preview"
                });
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            if (path.EndsWith($"/approvals/{approval:D}", StringComparison.Ordinal))
                return Reply(new
                {
                    Id = approval, CompanyId = company, TargetEntityType = "customer_collection_reminder",
                    TargetEntityId = reminder, Status = "pending", ApprovalType = "customer_collection_reminder_send",
                    ThresholdContext = new { invoiceId = invoice, sourceHash = matches ? "current" : "different" }
                });
            if (path.EndsWith("/receivables/aging", StringComparison.Ordinal))
                return Reply(new { Currency = "SEK", Items = new[] { new
                {
                    InvoiceId = invoice, CustomerId = customer, CustomerName = "Customer", InvoiceNumber = "INV-1",
                    DaysOverdue = 12, OpenAmount = 100m, Currency = "SEK", RecommendedAction = "Review",
                    EvidenceCitations = Array.Empty<string>()
                } } });
            return Reply(new { Items = Array.Empty<object>() });
        })) { BaseAddress = new("http://localhost/") };
        context.Services.AddSingleton(new FinanceApiClient(new CompanyApiTransport(api)));
        context.Services.AddSingleton(new OnboardingApiClient(api));
        context.Services.AddSingleton(new ApprovalApiClient(api));
        context.Services.AddSingleton<FinanceAccessResolver>();
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo($"/finance/receivables?companyId={company:D}&view=collections");
        var page = context.RenderComponent<ReceivablesPage>(parameters => parameters.Add(item => item.CompanyId, company));
        page.WaitForAssertion(() => Assert.Contains("INV-1", page.Find(".collections-summary").TextContent));
        page.Find(".collections-actions button:first-child").Click();
        page.WaitForAssertion(() =>
        {
            Assert.Contains("Reminder preview", page.Find(".prepared-reminder").TextContent);
            Assert.Empty(page.FindAll(".prepared-reminder > button"));
            if (matches)
                Assert.Single(page.FindAll(".prepared-reminder .vc-decision-review"));
            else
            {
                Assert.Empty(page.FindAll(".prepared-reminder .vc-decision-review"));
                Assert.Single(page.FindAll(".inline-finance-approval [role=alert]"));
            }
            Assert.EndsWith("&view=collections", navigation.Uri, StringComparison.Ordinal);
        });
    }

    private static object Schedule(Guid id, Guid companyId, string name) => new
    {
        Id = id, CompanyId = companyId, Name = name, CustomerName = "Customer", Status = "draft", Cadence = "monthly",
        NextOccurrenceDate = new DateOnly(2026, 12, 15), DeliveryIntent = "manual", RecentOccurrences = Array.Empty<object>()
    };

    private static HttpResponseMessage Reply(object value) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
