using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class TestCompanyDuplicateNameSqlServerTests
{
    [ApiSqlServerFact]
    public async Task Concurrent_different_request_keys_cannot_create_same_name_twice()
    {
        var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable)!)
        {
            InitialCatalog = $"virtualcompany_duplicate_name_{Guid.NewGuid():N}", MultipleActiveResultSets = false
        };
        using var factory = new TestWebApplicationFactory(TimeProvider.System,
            new Dictionary<string, string?> { ["TestCompanies:CreationEnabled"] = "true" },
            sqlServerConnectionString: connection.ConnectionString);
        using var first = TestCompanyProvisioningTests.Client(factory, "name-owner");
        using var second = TestCompanyProvisioningTests.Client(factory, "name-owner");
        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/api/auth/me")).StatusCode);
        var requests = new[]
        {
            new CreateTestCompanyRequest("name-1", "Concurrent Test", true, true),
            new CreateTestCompanyRequest("name-2", "  concurrent test  ", true, true)
        };
        var responses = await Task.WhenAll(first.PostAsJsonAsync("/api/test-companies", requests[0]),
            second.PostAsJsonAsync("/api/test-companies", requests[1]));
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.OK);
        var conflict = Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict);
        Assert.Contains(TestCompanyReasonCodes.NameConflict, await conflict.Content.ReadAsStringAsync());
        var winner = Array.FindIndex(responses, x => x.StatusCode == HttpStatusCode.OK);
        var original = (await responses[winner].Content.ReadFromJsonAsync<CreateTestCompanyResult>())!;
        var replay = await first.PostAsJsonAsync("/api/test-companies", requests[winner]);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(original.CompanyId, (await replay.Content.ReadFromJsonAsync<CreateTestCompanyResult>())!.CompanyId);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        Assert.Single(await db.Companies.ToListAsync());
        Assert.Single(await db.TestCompanyProfiles.IgnoreQueryFilters().ToListAsync());
        Assert.Single(await db.AuditEvents.IgnoreQueryFilters().Where(x => x.Action == "company.test_created").ToListAsync());
    }
}
