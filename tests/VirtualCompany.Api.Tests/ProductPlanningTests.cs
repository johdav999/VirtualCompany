using System.Net;
using System.Net.Http.Json;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Api.Tests;

public sealed class ProductPlanningTests
{
    [Fact]
    public async Task Members_link_sales_notes_and_support_cases_and_review_them_in_products()
    {
        using var factory = new TestWebApplicationFactory();
        var company = await SeedCompanyAsync(factory, "studio", includeReader: true);
        var other = await SeedCompanyAsync(factory, "other");
        var noteId = Guid.NewGuid();
        var leadId = Guid.NewGuid();
        var supportId = Guid.NewGuid();
        var foreignCaseId = Guid.NewGuid();
        await factory.SeedAsync(db =>
        {
            db.CompanyResponsibilityAssignments.Add(new CompanyResponsibilityAssignment(Guid.NewGuid(), company.Id,
                ResponsibilityArea.CustomerSupport, ResponsibilityAssignmentKind.Primary, company.OwnerMembershipId,
                null, AgentAutonomyLevel.Level1, null, null));
            db.Leads.Add(new Lead(leadId, company.Id, "Team plan", SalesPipelineStage.NewStageId));
            db.SalesActivities.Add(new SalesActivity(noteId, company.Id, "customer_context", "A customer requested a team licence.",
                DateTime.UtcNow, leadId: leadId));
            db.SupportCases.AddRange(
                new SupportCase(supportId, company.Id, "SUP-42", "Report exports", "CSV export is requested.", "web"),
                new SupportCase(foreignCaseId, other.Id, "SUP-99", "Foreign case", "Private feedback", "web"));
            return Task.CompletedTask;
        });
        using var member = Client(factory, company, "studio-reader");
        using var owner = Client(factory, company, "studio-owner");
        var notePath = $"{company.Route}/feedback-sources/SalesNote/{noteId:D}";
        var casePath = $"{company.Route}/feedback-sources/SupportCase/{supportId:D}";
        var foreignPath = $"{company.Route}/feedback-sources/SupportCase/{foreignCaseId:D}";
        var ownLink = new SetProductFeedbackLinkRequest(company.ProductId, null);
        var selection = (await member.GetFromJsonAsync<ProductFeedbackLinkDto>(notePath))!;
        Assert.Null(selection.ProductId);
        Assert.Equal(company.ProductId, Assert.Single(selection.Products).Id);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(foreignPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsJsonAsync(foreignPath, ownLink)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(casePath, ownLink with { ProductId = other.ProductId })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(casePath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync(casePath, ownLink)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await member.PutAsJsonAsync(notePath, ownLink)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await member.PutAsJsonAsync(notePath, ownLink)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync(casePath, ownLink)).StatusCode);
        Assert.Equal(company.ProductId, (await owner.GetFromJsonAsync<ProductFeedbackLinkDto>(casePath))!.ProductId);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(casePath, new SetProductFeedbackLinkRequest(null, null))).StatusCode);

        var memberOverview = (await member.GetFromJsonAsync<ProductPlanningDto>(company.Route))!;
        var salesNote = Assert.Single(memberOverview.LinkedFeedback);
        Assert.Equal(ProductFeedbackSourceKind.SalesNote, salesNote.Kind);
        Assert.Equal((noteId, company.ProductId, leadId, "A customer requested a team licence."),
            (salesNote.Id, salesNote.ProductId, salesNote.LeadId!.Value, salesNote.Summary));
        var ownerOverview = (await owner.GetFromJsonAsync<ProductPlanningDto>(company.Route))!;
        var supportCase = Assert.Single(ownerOverview.LinkedFeedback, x => x.Kind == ProductFeedbackSourceKind.SupportCase);
        Assert.Equal((supportId, company.ProductId, "SUP-42 · Report exports", "CSV export is requested."),
            (supportCase.Id, supportCase.ProductId, supportCase.Title, supportCase.Summary));

        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync(casePath,
            new SetProductFeedbackLinkRequest(null, company.ProductId))).StatusCode);
        var afterRemoval = (await owner.GetFromJsonAsync<ProductPlanningDto>(company.Route))!;
        Assert.Equal(salesNote, Assert.Single(afterRemoval.LinkedFeedback));
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/support/cases/{supportId:D}")).StatusCode);
    }

    [Fact]
    public async Task Feedback_and_roadmap_actions_survive_reload_and_reject_stale_edits()
    {
        var clock = new PlanningClock();
        using var factory = new TestWebApplicationFactory(clock);
        var company = await SeedCompanyAsync(factory, "studio", includeReader: true);
        using var owner = Client(factory, company, "studio-owner");
        using var reader = Client(factory, company, "studio-reader");

        var workspace = (await owner.GetFromJsonAsync<ProductPlanningDto>(company.Route))!;
        Assert.True(workspace.CanManage);
        var assignee = Assert.Single(workspace.Owners, x => x.Name == "Studio reader");
        Assert.True(assignee.IsActive);

        const string tracker = "https://github.com/example/studio/issues/42";
        var itemRequest = new SaveProductRoadmapItemRequest(company.ProductId, "Team licence",
            "Interview two resellers", assignee.Id, ProductRoadmapHorizon.Now, false, tracker);
        using var invalidLink = await owner.PostAsJsonAsync($"{company.Route}/items", itemRequest with
        {
            TrackerUrl = "http://github.com/example/studio/issues/42"
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalidLink.StatusCode);

        var feedback = await AddFeedbackAsync(owner, company, "A reseller asked for a team licence.");
        var item = await SaveItemAsync(owner, company, itemRequest);
        Assert.NotEqual(Guid.Empty, item.Id);
        Assert.Equal(tracker, item.TrackerUrl);
        Assert.Equal(assignee.Id, item.OwnerId);
        Assert.Equal(company.ProductId, item.ProductId);

        clock.Now = clock.Now.AddMinutes(1);
        var edit = itemRequest with { Id = item.Id, ExpectedUpdatedAtUtc = item.UpdatedAtUtc };
        var completed = await SaveItemAsync(owner, company, edit with
        {
            Horizon = ProductRoadmapHorizon.Next,
            IsCompleted = true
        });
        using var stale = await owner.PostAsJsonAsync($"{company.Route}/items", edit with { NextAction = "Overwrite" });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        var afterCompletion = (await reader.GetFromJsonAsync<ProductPlanningDto>(company.Route))!;
        Assert.False(afterCompletion.CanManage);
        var savedRecord = Assert.Single(afterCompletion.Items);
        Assert.Equal(completed, savedRecord);
        Assert.True(savedRecord.IsCompleted);
        Assert.Equal(ProductRoadmapHorizon.Next, savedRecord.Horizon);
        Assert.Equal(feedback, Assert.Single(afterCompletion.Feedback));

        clock.Now = clock.Now.AddMinutes(1);
        var reopened = await SaveItemAsync(owner, company, edit with
        {
            ExpectedUpdatedAtUtc = completed.UpdatedAtUtc,
            Horizon = ProductRoadmapHorizon.Later,
            TrackerUrl = null
        });
        Assert.False(reopened.IsCompleted);
        Assert.Null(reopened.TrackerUrl);
        using var deleted = await owner.DeleteAsync($"{company.Route}/feedback/{feedback.Id:D}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        var reloaded = (await owner.GetFromJsonAsync<ProductPlanningDto>(company.Route))!;
        Assert.Empty(reloaded.Feedback);
        Assert.Equal(reopened, Assert.Single(reloaded.Items));
        Assert.Equal(ProductRoadmapHorizon.Later, reopened.Horizon);
    }

    [Fact]
    public async Task Only_managers_write_and_company_boundaries_apply_to_routes_and_references()
    {
        using var factory = new TestWebApplicationFactory();
        var company = await SeedCompanyAsync(factory, "studio", includeReader: true);
        var other = await SeedCompanyAsync(factory, "other");
        using var owner = Client(factory, company, "studio-owner");
        using var reader = Client(factory, company, "studio-reader");
        using var otherOwner = Client(factory, other, "other-owner");
        using var ownerInOtherContext = Client(factory, other, "studio-owner");

        var localFeedback = await AddFeedbackAsync(owner, company, "Local feedback");
        var foreignFeedback = await AddFeedbackAsync(otherOwner, other, "Restricted feedback");
        var itemRequest = new SaveProductRoadmapItemRequest(company.ProductId, "Local plan", "Review demand",
            company.OwnerMembershipId, ProductRoadmapHorizon.Now, false, null);
        var foreignItem = await SaveItemAsync(otherOwner, other, itemRequest with
        {
            ProductId = other.ProductId,
            OwnerId = other.OwnerMembershipId,
            Title = "Restricted plan"
        });

        using var foreignRead = await ownerInOtherContext.GetAsync(other.Route);
        Assert.Equal(HttpStatusCode.Forbidden, foreignRead.StatusCode);
        var workspace = (await reader.GetFromJsonAsync<ProductPlanningDto>(company.Route))!;
        Assert.Equal(localFeedback, Assert.Single(workspace.Feedback));
        Assert.Empty(workspace.Items);
        Assert.DoesNotContain(workspace.Owners, candidate => candidate.Id == other.OwnerMembershipId);

        using var memberAdd = await reader.PostAsJsonAsync($"{company.Route}/feedback",
            new AddProductFeedbackRequest(company.ProductId, "Unauthorized feedback"));
        Assert.Equal(HttpStatusCode.Forbidden, memberAdd.StatusCode);
        using var memberDelete = await reader.DeleteAsync($"{company.Route}/feedback/{localFeedback.Id:D}");
        Assert.Equal(HttpStatusCode.Forbidden, memberDelete.StatusCode);
        using var memberSave = await reader.PostAsJsonAsync($"{company.Route}/items", itemRequest);
        Assert.Equal(HttpStatusCode.Forbidden, memberSave.StatusCode);

        using var wrongProduct = await owner.PostAsJsonAsync($"{company.Route}/feedback",
            new AddProductFeedbackRequest(other.ProductId, "Foreign product"));
        Assert.Equal(HttpStatusCode.BadRequest, wrongProduct.StatusCode);
        using var wrongItemProduct = await owner.PostAsJsonAsync($"{company.Route}/items",
            itemRequest with { ProductId = other.ProductId });
        Assert.Equal(HttpStatusCode.BadRequest, wrongItemProduct.StatusCode);
        using var wrongOwner = await owner.PostAsJsonAsync($"{company.Route}/items",
            itemRequest with { OwnerId = other.OwnerMembershipId });
        Assert.Equal(HttpStatusCode.BadRequest, wrongOwner.StatusCode);
        using var foreignDelete = await owner.DeleteAsync($"{company.Route}/feedback/{foreignFeedback.Id:D}");
        Assert.Equal(HttpStatusCode.NotFound, foreignDelete.StatusCode);
        using var foreignEdit = await owner.PostAsJsonAsync($"{company.Route}/items", itemRequest with
        {
            Id = foreignItem.Id,
            ExpectedUpdatedAtUtc = foreignItem.UpdatedAtUtc
        });
        Assert.Equal(HttpStatusCode.NotFound, foreignEdit.StatusCode);

        var foreignWorkspace = (await otherOwner.GetFromJsonAsync<ProductPlanningDto>(other.Route))!;
        Assert.Equal(foreignFeedback, Assert.Single(foreignWorkspace.Feedback));
        Assert.Equal(foreignItem, Assert.Single(foreignWorkspace.Items));
    }

    private static async Task<ProductFeedbackDto> AddFeedbackAsync(HttpClient client, PlanningCompany company, string summary)
    {
        using var response = await client.PostAsJsonAsync($"{company.Route}/feedback", new AddProductFeedbackRequest(company.ProductId, summary));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ProductFeedbackDto>())!;
    }

    private static async Task<ProductRoadmapItemDto> SaveItemAsync(HttpClient client, PlanningCompany company,
        SaveProductRoadmapItemRequest request)
    {
        using var response = await client.PostAsJsonAsync($"{company.Route}/items", request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ProductRoadmapItemDto>())!;
    }

    private static async Task<PlanningCompany> SeedCompanyAsync(TestWebApplicationFactory factory, string slug, bool includeReader = false)
    {
        var company = new PlanningCompany(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var ownerId = Guid.NewGuid();
        await factory.SeedAsync(db =>
        {
            db.Companies.Add(new Company(company.Id, slug));
            db.Users.Add(new User(ownerId, $"{slug}-owner@example.com", $"{slug} owner", "dev-header", $"{slug}-owner"));
            db.CompanyMemberships.Add(new CompanyMembership(company.OwnerMembershipId, company.Id, ownerId,
                CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            if (includeReader)
            {
                var readerId = Guid.NewGuid();
                db.Users.Add(new User(readerId, $"{slug}-reader@example.com", "Studio reader", "dev-header", $"{slug}-reader"));
                db.CompanyMemberships.Add(new CompanyMembership(Guid.NewGuid(), company.Id, readerId,
                    CompanyMembershipRole.Employee, CompanyMembershipStatus.Active));
            }
            db.Set<CatalogProduct>().Add(new CatalogProduct
            {
                Id = company.ProductId,
                CompanyId = company.Id,
                Code = "TEAM",
                OwnerId = ownerId
            });
            var productRevision = new CatalogProductRevision
            {
                Id = Guid.NewGuid(), CompanyId = company.Id, ProductId = company.ProductId,
                ProductType = "product", Name = "Team plan", Description = "Team access", Capabilities = "Shared access",
                Limitations = "Five accounts"
            };
            var offering = new CatalogOffering
            {
                Id = Guid.NewGuid(), CompanyId = company.Id, ProductId = company.ProductId, Code = "TEAM-OFFER"
            };
            var revision = new CatalogOfferingRevision
            {
                Id = Guid.NewGuid(), CompanyId = company.Id, ProductId = company.ProductId, ProductRevisionId = productRevision.Id,
                OfferingId = offering.Id, Revision = 1, Name = "Team plan", Summary = "Team access", Conditions = "Five accounts",
                Unit = "licence", PriceType = "quote", CreatedBy = ownerId, CreatedUtc = DateTime.UtcNow
            };
            var approvalId = Guid.NewGuid();
            revision.Submit(approvalId);
            revision.Decide(approvalId, approved: true);
            db.AddRange(productRevision, offering, revision);
            return Task.CompletedTask;
        });
        return company;
    }

    private static HttpClient Client(TestWebApplicationFactory factory, PlanningCompany company, string subject)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Company-Id", company.Id.ToString("D"));
        client.DefaultRequestHeaders.Add("X-Dev-Auth-Subject", subject);
        client.DefaultRequestHeaders.Add("X-Dev-Auth-Email", $"{subject}@example.com");
        if (subject == "studio-reader")
            client.DefaultRequestHeaders.Add("X-Dev-Auth-DisplayName", "Studio reader");
        return client;
    }

    private sealed record PlanningCompany(Guid Id, Guid ProductId, Guid OwnerMembershipId)
    {
        public string Route => $"api/companies/{Id:D}/products/planning";
    }

    private sealed class PlanningClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
