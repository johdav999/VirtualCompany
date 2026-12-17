using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Api.Tests;

public sealed class ProductCatalogTests
{
    [Fact]
    public async Task Catalog_requires_company_owner_and_review_and_preserves_prior_commercial_terms()
    {
        using var factory = new TestWebApplicationFactory();
        var company = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var employee = Guid.NewGuid();
        await factory.SeedAsync(db =>
        {
            db.Companies.AddRange(new Company(company, "Studio"), new Company(foreign, "Other"));
            var entries = new JsonObject();
            foreach (var name in new[] { "Nordljus", "Nordljus Plus" })
            {
                var sources = new JsonObject { [Guid.NewGuid().ToString("N")] = new JsonObject { ["values"] = new JsonArray("Spel") } };
                entries[Guid.NewGuid().ToString("N")] = new JsonObject { ["name"] = name, ["sources"] = sources };
            }
            var document = new CompanyKnowledgeDocument(Guid.NewGuid(), company, "Produktkatalog", CompanyKnowledgeDocumentType.Reference,
                "knowledge/product-catalog.md", null, "product-catalog.md", "text/markdown", ".md", 128,
                new() { ["onboardingEntries"] = entries }, new(company, "company"), "document-onboarding:product-catalog");
            document.MarkUploaded(document.StorageKey);
            document.MarkScanClean();
            document.MarkProcessing();
            document.MarkProcessed();
            db.CompanyKnowledgeDocuments.Add(document);
            db.Users.AddRange(new User(owner, "catalog@example.com", "Owner", "dev-header", "catalog"),
                new User(employee, "reader@example.com", "Reader", "dev-header", "reader"));
            db.CompanyMemberships.AddRange(
                new CompanyMembership(Guid.NewGuid(), company, owner, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
                new CompanyMembership(Guid.NewGuid(), company, employee, CompanyMembershipRole.Employee, CompanyMembershipStatus.Active));
            return Task.CompletedTask;
        });
        HttpClient Client(string name)
        {
            var client = factory.CreateClient();
            client.DefaultRequestHeaders.Add("X-Company-Id", company.ToString());
            client.DefaultRequestHeaders.Add("X-Dev-Auth-Subject", name);
            client.DefaultRequestHeaders.Add("X-Dev-Auth-Email", $"{name}@example.com");
            return client;
        }
        using var client = Client("catalog");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-GB");
        using var reader = Client("reader");
        var route = $"api/companies/{company}/products";
        var other = $"api/companies/{foreign}/products";
        var draft = new SaveCatalogDraftRequest("NL", "Nordljus", "product", "Spel", "En spelare", "Endast PC", null,
            "PC", "PC-licens", "Fullversion", "En användare", "licens", "fixed", 199m, "SEK", "inclusive", "SE", "website", null, null);
        Assert.False((await client.GetAsync(other)).IsSuccessStatusCode);
        Assert.False((await client.PostAsJsonAsync($"{other}/drafts", draft)).IsSuccessStatusCode);
        Assert.False((await reader.PostAsJsonAsync($"{route}/drafts", draft)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"{route}/drafts", draft with { PriceType = "quote" })).StatusCode);
        var imports = (await client.GetFromJsonAsync<CatalogImportDto[]>($"{route}/imports"))!;
        Assert.Equal(2, imports.Select(x => x.ProductCode).Distinct().Count());
        var import = draft with { ProductCode = imports[0].ProductCode, ProductName = imports[0].Title,
            OfferingCode = "IMPORTED", SourceDocumentId = imports[0].DocumentId };
        async Task<Guid> Import()
        {
            using var result = await client.PostAsJsonAsync($"{route}/drafts", import);
            result.EnsureSuccessStatusCode();
            var row = (await result.Content.ReadFromJsonAsync<OfferingRevisionDto>())!;
            Assert.Equal("draft", row.Status);
            return row.RevisionId;
        }
        Assert.Equal(await Import(), await Import());
        Assert.Empty((await reader.GetFromJsonAsync<OfferingRevisionDto[]>($"{route}/offerings"))!);

        async Task<Guid> Publish(SaveCatalogDraftRequest request)
        {
            using var saved = await client.PostAsJsonAsync($"{route}/drafts", request);
            saved.EnsureSuccessStatusCode();
            var id = (await saved.Content.ReadFromJsonAsync<OfferingRevisionDto>())!.RevisionId;
            Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"{route}/offerings/{id}")).StatusCode);
            using var submit = await client.PostAsJsonAsync($"{route}/{id}/submit", new { });
            submit.EnsureSuccessStatusCode();
            var approval = (await submit.Content.ReadFromJsonAsync<CatalogReviewDto>())!.ApprovalId;
            var path = $"api/companies/{company}/approvals/{approval}";
            var review = (await client.GetFromJsonAsync<ApprovalRequestDto>(path))!;
            Assert.False(review.Review!.ProposalChanged);
            Assert.Equal(request.Name, review.AffectedDataSummary);
            var price = Assert.Single(review.Review.Comparison, field => field.Key == "price");
            Assert.Contains(request.Amount!.Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), price.Proposed);
            var capabilities = Assert.Single(review.Review.Comparison, field => field.Key == "capabilities");
            Assert.Equal(request.Capabilities, capabilities.Proposed);
            Assert.Equal(request.PreviousRevisionId is null ? null : draft.Capabilities, capabilities.Before);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"{route}/drafts", request with { PreviousRevisionId = id })).StatusCode);
            (await client.PostAsJsonAsync($"{path}/decisions", new ApprovalDecisionCommand(approval, "approve",
                ClientRequestId: Guid.NewGuid(), ReviewToken: review.Review.Token))).EnsureSuccessStatusCode();
            return id;
        }
        var first = await Publish(draft);
        var second = await Publish(draft with { Amount = 249m, Capabilities = "Två spelare", PreviousRevisionId = first });
        Assert.Empty((await reader.GetFromJsonAsync<OfferingRevisionDto[]>($"{route}/offerings?market=NO"))!);
        Assert.Equal(second, Assert.Single((await reader.GetFromJsonAsync<OfferingRevisionDto[]>($"{route}/offerings?market=SE"))!).RevisionId);
        var history = (await reader.GetFromJsonAsync<OfferingRevisionDto>($"{route}/offerings/{first}"))!;
        Assert.False(history.IsAvailable);
        Assert.Equal(199m, history.Amount);
        (await client.PostAsJsonAsync($"{route}/{second}/retire", new { })).EnsureSuccessStatusCode();
        Assert.Empty((await reader.GetFromJsonAsync<OfferingRevisionDto[]>($"{route}/offerings"))!);
    }
}
