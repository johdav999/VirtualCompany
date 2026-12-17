using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Components.Work;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class CatalogApprovalWorkspaceTests
{
    [Fact]
    public void Catalog_review_keeps_one_outcome_and_updates_the_selected_queue_row()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        using var handler = new ReviewHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(new ApprovalApiClient(client));
        var cut = context.RenderComponent<WorkApprovalsPanel>(p => p.Add(x => x.CompanyId, handler.Company)
            .Add(x => x.SelectedId, handler.Request));

        cut.WaitForAssertion(() => Assert.Contains("Publish product offering", cut.Markup));
        Assert.Contains("Magni", cut.Find(".approval-queue-label").TextContent);
        Assert.DoesNotContain("Payment", cut.Markup);
        Assert.DoesNotContain("catalog_offering_revision:", cut.Markup);
        Assert.Contains("Pull and Push", cut.Markup);
        Assert.Contains("Pull, Push and Stick", cut.Markup);
        Assert.Contains($"revisionId={handler.Offering:D}", cut.Find("a[href*='/products?']").GetAttribute("href"));

        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Approve").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindAll(".vc-decision-outcome"));
            Assert.Equal("approved", cut.Find(".approval-queue-status").GetAttribute("data-status"));
        });
        Assert.Empty(cut.FindAll("textarea"));
        Assert.Equal(1, handler.Writes);
    }

    private sealed class ReviewHandler : HttpMessageHandler
    {
        public readonly Guid Company = Guid.NewGuid(), Request = Guid.NewGuid(), Offering = Guid.NewGuid();
        private readonly Guid step = Guid.NewGuid();
        public int Writes { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var detail = new ApprovalRequestViewModel
            {
                CompanyId = Company, Id = Request, TargetEntityId = Offering,
                TargetEntityType = "catalog_offering_revision", ApprovalType = "catalog_publication",
                Status = "pending", AffectedDataSummary = $"catalog_offering_revision: {Offering:N}",
                RationaleSummary = "This action exceeded a configured approval threshold.",
                AffectedEntities = [new() { EntityType = "catalog_offering_revision", Label = "Magni" }],
                CurrentStep = new() { Id = step },
                Review = new()
                {
                    Token = "catalog-review-token", CanDecide = true,
                    Comparison = [new() { Key = "capabilities", Field = "Capabilities", Before = "Pull and Push", Proposed = "Pull, Push and Stick" }]
                }
            };
            if (request.Method == HttpMethod.Post)
            {
                Writes++;
                detail.Status = "approved";
                detail.CurrentStep = null;
                detail.Review.CanDecide = false;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = JsonContent.Create(new ApprovalDecisionResultViewModel { Approval = detail, IsFinalized = true }) });
            }

            // Return the older pending queue snapshot to exercise read-after-write reconciliation.
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri!.AbsolutePath.EndsWith(Request.ToString("D"), StringComparison.Ordinal)
                    ? JsonContent.Create(detail) : JsonContent.Create(new[] { detail })
            });
        }
    }
}
