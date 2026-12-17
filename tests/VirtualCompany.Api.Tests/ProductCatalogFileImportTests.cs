using System.Net;
using System.Net.Http.Json;
using System.Text;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Api.Tests;

public sealed class ProductCatalogFileImportTests
{
    [Fact]
    public async Task Import_is_company_scoped_repeatable_and_publishes_only_through_catalog_approval()
    {
        using var factory = new TestWebApplicationFactory();
        var company = Guid.NewGuid();
        var otherCompany = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var reader = Guid.NewGuid();
        await factory.SeedAsync(db =>
        {
            db.Companies.AddRange(new Company(company, "Import company"), new Company(otherCompany, "Other"));
            db.Users.AddRange(
                new User(owner, "import-owner@example.com", "Owner", "dev-header", "import-owner"),
                new User(reader, "import-reader@example.com", "Reader", "dev-header", "import-reader"));
            db.CompanyMemberships.AddRange(
                new CompanyMembership(Guid.NewGuid(), company, owner, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
                new CompanyMembership(Guid.NewGuid(), company, reader, CompanyMembershipRole.Employee, CompanyMembershipStatus.Active));
            return Task.CompletedTask;
        });

        using var client = CreateClient("import-owner");
        using var employee = CreateClient("import-reader");
        var route = $"api/companies/{company:D}/products";
        const string header = "SKU,Name,Type,Price,Description\n";
        var firstFile = header + "00012,Desk lamp,product,19.95,Dimmable lamp\nINSTALL,Installation,service,,On-site setup\n";
        var updatedFile = firstFile.Replace("19.95", "24.95", StringComparison.Ordinal);
        var wrongFile = firstFile.Replace("19.95", "oops", StringComparison.Ordinal);

        using var forbidden = await employee.PostAsync($"{route}/file-imports/preview", Upload(firstFile));
        Assert.False(forbidden.IsSuccessStatusCode);
        using var foreign = await client.PostAsync($"api/companies/{otherCompany:D}/products/file-imports/preview", Upload(firstFile));
        Assert.False(foreign.IsSuccessStatusCode);

        var invalid = await Preview(wrongFile);
        Assert.Null(invalid.PreviewToken);
        Assert.Contains(invalid.Rows, row => row.Action == "blocked" && row.Issues.Count > 0);
        Assert.Empty((await client.GetFromJsonAsync<CatalogDto>(route))!.Revisions);

        var preview = await Preview(firstFile);
        Assert.NotNull(preview.PreviewToken);
        Assert.All(preview.Rows, row => Assert.Equal("new", row.Action));
        Assert.Contains(preview.Rows, row => row.ProductCode == "00012" && row.Amount == 19.95m);
        Assert.Contains(preview.Rows, row => row.ProductType == "service" && row.PriceType == "quote");
        Assert.Empty((await client.GetFromJsonAsync<CatalogDto>(route))!.Revisions);

        using var mismatch = await client.PostAsync($"{route}/file-imports/commit", Upload(updatedFile, preview.PreviewToken));
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        using var deniedCommit = await employee.PostAsync($"{route}/file-imports/commit", Upload(firstFile, preview.PreviewToken));
        Assert.False(deniedCommit.IsSuccessStatusCode);
        var imported = await Commit(firstFile, preview.PreviewToken);
        Assert.Equal(2, imported.Created);
        var retry = await Commit(firstFile, preview.PreviewToken);
        Assert.Equal(imported.RevisionIds.ToArray(), retry.RevisionIds.ToArray());
        Assert.Empty((await employee.GetFromJsonAsync<OfferingRevisionDto[]>($"{route}/offerings"))!);
        var drafts = (await client.GetFromJsonAsync<CatalogDto>(route))!.Revisions;
        Assert.All(drafts, draft => Assert.Equal("draft", draft.Status));

        var repeated = await Preview(firstFile);
        Assert.All(repeated.Rows, row => Assert.Equal("unchanged", row.Action));
        Assert.Equal(2, (await client.GetFromJsonAsync<CatalogDto>(route))!.Revisions.Count);

        var lamp = Assert.Single(drafts.Where(x => x.ProductCode == "00012"));
        var beforeApproval = await Preview(updatedFile);
        await Approve(lamp.RevisionId);
        using var staleForm = Upload(updatedFile, Assert.IsType<string>(beforeApproval.PreviewToken));
        using var stale = await client.PostAsync($"{route}/file-imports/commit", staleForm);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var next = await Preview(updatedFile);
        Assert.Equal("update", Assert.Single(next.Rows.Where(x => x.ProductCode == "00012")).Action);
        var changed = await Commit(updatedFile, Assert.IsType<string>(next.PreviewToken));
        Assert.Equal(1, changed.Created);
        Assert.Equal(1, changed.Unchanged);
        Assert.Equal(19.95m, Assert.Single((await employee.GetFromJsonAsync<OfferingRevisionDto[]>($"{route}/offerings"))!).Amount);
        await Approve(Assert.Single(changed.RevisionIds));
        Assert.Equal(24.95m, Assert.Single((await employee.GetFromJsonAsync<OfferingRevisionDto[]>($"{route}/offerings"))!).Amount);
        var original = await employee.GetFromJsonAsync<OfferingRevisionDto>($"{route}/offerings/{lamp.RevisionId:D}");
        Assert.Equal(19.95m, original!.Amount);
        Assert.False(original.IsAvailable);

        HttpClient CreateClient(string subject)
        {
            var result = factory.CreateClient();
            result.DefaultRequestHeaders.Add("X-Company-Id", company.ToString());
            result.DefaultRequestHeaders.Add("X-Dev-Auth-Subject", subject);
            result.DefaultRequestHeaders.Add("X-Dev-Auth-Email", $"{subject}@example.com");
            return result;
        }

        async Task<CatalogFileImportPreview> Preview(string csv)
        {
            using var form = Upload(csv);
            using var response = await client.PostAsync($"{route}/file-imports/preview", form);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<CatalogFileImportPreview>())!;
        }

        async Task<CatalogFileImportResult> Commit(string csv, string token)
        {
            using var form = Upload(csv, token);
            using var response = await client.PostAsync($"{route}/file-imports/commit", form);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<CatalogFileImportResult>())!;
        }

        async Task Approve(Guid revisionId)
        {
            using var submit = await client.PostAsJsonAsync($"{route}/{revisionId:D}/submit", new { });
            Assert.True(submit.IsSuccessStatusCode, await submit.Content.ReadAsStringAsync());
            var approval = (await submit.Content.ReadFromJsonAsync<CatalogReviewDto>())!.ApprovalId;
            var path = $"api/companies/{company:D}/approvals/{approval:D}";
            var details = await client.GetFromJsonAsync<ApprovalRequestDto>(path);
            using var decision = await client.PostAsJsonAsync($"{path}/decisions",
                new ApprovalDecisionCommand(approval, "approve", ClientRequestId: Guid.NewGuid(), ReviewToken: details!.Review!.Token));
            Assert.True(decision.IsSuccessStatusCode, await decision.Content.ReadAsStringAsync());
        }
    }

    private static MultipartFormDataContent Upload(string csv, string? token = null)
    {
        var mapping = new Dictionary<string, int>
        {
            ["productCode"] = 0, ["name"] = 1, ["productType"] = 2, ["amount"] = 3, ["description"] = 4
        };
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(csv, Encoding.UTF8, "text/csv"), "file", "items.csv");
        form.Add(JsonContent.Create(new CatalogFileImportOptions(NumberCulture: "en-US", Currency: "USD",
            TaxBasis: "exclusive", Mapping: mapping)), "options");
        if (token is not null) form.Add(new StringContent(token), "previewToken");
        return form;
    }
}
