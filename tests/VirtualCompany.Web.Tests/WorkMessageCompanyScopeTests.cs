using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Components.Work;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class WorkMessageCompanyScopeTests
{
    [Fact]
    public async Task Outbound_requests_carry_company_context_for_each_read_and_decision()
    {
        var company = Guid.NewGuid();
        var otherCompany = Guid.NewGuid();
        var item = Guid.NewGuid();
        using var handler = new QueueHandler { MissingItemCompany = otherCompany };
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        var client = new SalesAutomationApiClient(new CompanyApiTransport(http), offlineMode: false);

        await client.ListReviewQueueAsync(company);
        Assert.Null(await client.GetReviewAsync(otherCompany, item));
        await client.ApproveAsync(company, item, "Reviewed");
        await client.RejectAsync(company, item, "Reviewed");
        await client.EditAndApproveAsync(company, item, new("Subject", "Body", null));
        await client.GetPolicyAsync(company);
        await client.UpdatePolicyAsync(company, new(false, 25, true, true, true, true, 10080, null));

        var queue = "/api/review-queue/outbound";
        var policy = "/api/automation/outbound-policy";
        Assert.Collection(handler.Requests,
            request => Assert.Equal((HttpMethod.Get, queue, company), request),
            request => Assert.Equal((HttpMethod.Get, $"{queue}/{item:D}", otherCompany), request),
            request => Assert.Equal((HttpMethod.Post, $"{queue}/{item:D}/approve", company), request),
            request => Assert.Equal((HttpMethod.Post, $"{queue}/{item:D}/reject", company), request),
            request => Assert.Equal((HttpMethod.Post, $"{queue}/{item:D}/edit-and-approve", company), request),
            request => Assert.Equal((HttpMethod.Get, policy, company), request),
            request => Assert.Equal((HttpMethod.Put, policy, company), request));
    }

    [Fact]
    public void Work_messages_shows_a_localized_error_and_retries_for_the_same_company()
    {
        var previousCulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("sv-SE");
        try
        {
            var company = Guid.NewGuid();
            using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
            using var handler = new QueueHandler { FailNext = true };
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
            context.Services.AddSingleton(new SalesAutomationApiClient(new CompanyApiTransport(http), offlineMode: false));
            var view = context.RenderComponent<WorkMessagesPanel>(parameters => parameters.Add(x => x.CompanyId, company));

            view.WaitForAssertion(() => Assert.Contains("Det gick inte att läsa in meddelanden", view.Find("[role=alert]").TextContent));
            Assert.DoesNotContain("Bad Request", view.Markup);

            view.Find("[role=alert] button").Click();

            view.WaitForAssertion(() => Assert.Contains("Inga meddelanden behöver granskas", view.Find(".vc-work-list h2").TextContent));
            Assert.Empty(view.FindAll("[role=alert]"));
            Assert.Equal(2, handler.Requests.Count);
            Assert.All(handler.Requests, request => Assert.Equal(company, request.Company));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousCulture;
        }
    }

    private sealed class QueueHandler : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, string Path, Guid Company)> Requests = [];
        public Guid? MissingItemCompany { get; init; }
        public bool FailNext { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var company = Guid.Parse(Assert.Single(request.Headers.GetValues("X-Company-Id")));
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add((request.Method, path, company));
            if (FailNext)
            {
                FailNext = false;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
            }

            if (company == MissingItemCompany)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            HttpContent content = path.EndsWith("/outbound", StringComparison.Ordinal)
                ? JsonContent.Create(Array.Empty<OutboundReviewQueueItemViewModel>())
                : path.EndsWith("/outbound-policy", StringComparison.Ordinal)
                    ? JsonContent.Create(new OutboundAutomationPolicyViewModel())
                    : JsonContent.Create<OutboundReviewQueueDetailViewModel?>(null);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
