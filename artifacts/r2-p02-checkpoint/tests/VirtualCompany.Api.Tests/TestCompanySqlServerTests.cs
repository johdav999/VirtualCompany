using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class TestCompanySqlServerTests
{
    private static SqlConnectionStringBuilder IsolatedConnection(string purpose) =>
        new(Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable)!)
        {
            InitialCatalog = $"virtualcompany_testcompany_{purpose}_{Guid.NewGuid():N}", MultipleActiveResultSets = false
        };

    [ApiSqlServerFact]
    public async Task Upgrade_preserves_existing_ordinary_and_sales_demo_companies_and_has_no_pending_model_changes()
    {
        var connection = IsolatedConnection("upgrade");
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlServer(connection.ConnectionString,
            sql => sql.MigrationsAssembly(typeof(VirtualCompany.Persistence.Migrations.Persistence.MigrationAssemblyMarker).Assembly.GetName().Name)).Options;
        await using var db = new VirtualCompanyDbContext(options);
        try
        {
            var migrations = db.Database.GetMigrations().ToArray();
            var index = Array.FindIndex(migrations, x => x.EndsWith("AddPersistentTestCompanyP01", StringComparison.Ordinal));
            Assert.True(index > 0);
            await db.GetService<IMigrator>().MigrateAsync(migrations[index - 1]);
            var ordinaryId = Guid.NewGuid();
            var legacyId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT companies (Id,Name,CreatedUtc,UpdatedUtc,finance_seed_status_updated_at)
                    VALUES ({ordinaryId},N'Existing ordinary company',SYSUTCDATETIME(),SYSUTCDATETIME(),SYSUTCDATETIME());
                INSERT companies (Id,Name,CreatedUtc,UpdatedUtc,finance_seed_status_updated_at,is_demo_tenant,demo_scenario_key,demo_scenario_version)
                    VALUES ({legacyId},N'Existing sales demo',SYSUTCDATETIME(),SYSUTCDATETIME(),SYSUTCDATETIME(),1,N'northstar-sales',1);
                """);
            var accountId = Guid.NewGuid();
            db.FinanceAccounts.Add(new FinanceAccount(accountId, ordinaryId, "R1KEEP", "Existing cash account", "asset", "SEK", 12345.67m, DateTime.UtcNow));
            await db.SaveChangesAsync();
            // This deliberately upgrades the pre-feature schema through the entire current R1 history.
            await db.Database.MigrateAsync();
            var ordinary = await db.Companies.AsNoTracking().SingleAsync(x => x.Id == ordinaryId);
            var legacy = await db.Companies.AsNoTracking().SingleAsync(x => x.Id == legacyId);
            Assert.False(ordinary.IsTestCompany);
            Assert.False(legacy.IsTestCompany);
            Assert.True(legacy.IsDemoTenant);
            Assert.Equal("northstar-sales", legacy.DemoScenarioKey);
            Assert.Empty(await db.TestCompanyProfiles.IgnoreQueryFilters().ToListAsync());
            Assert.False(db.Database.HasPendingModelChanges());
            await using var restarted = new VirtualCompanyDbContext(options);
            Assert.Equal(ordinary.Name, (await restarted.Companies.FindAsync(ordinaryId))!.Name);
            var retainedAccount = await restarted.FinanceAccounts.IgnoreQueryFilters().SingleAsync(x => x.Id == accountId);
            Assert.Equal(ordinaryId, retainedAccount.CompanyId);
            Assert.Equal("R1KEEP", retainedAccount.Code);
            Assert.Equal("SEK", retainedAccount.Currency);
            Assert.Equal(12345.67m, retainedAccount.OpeningBalance);
            Assert.Equal(migrations, (await restarted.Database.GetAppliedMigrationsAsync()).ToArray());
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    [ApiSqlServerFact]
    public async Task Concurrent_requests_recover_same_company_and_new_host_rehydrates_selection_and_profile()
    {
        var connection = IsolatedConnection("concurrent");
        var enabled = new Dictionary<string, string?> { ["TestCompanies:CreationEnabled"] = "true" };
        using var factory = new TestWebApplicationFactory(TimeProvider.System, enabled, sqlServerConnectionString: connection.ConnectionString);
        using var first = TestCompanyProvisioningTests.Client(factory, "sql-owner");
        // Resolve the identity before racing company provisioning, avoiding unrelated first-login identity races.
        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/api/auth/me")).StatusCode);
        var request = new CreateTestCompanyRequest("sql-recovery", "SQL Test Company", true);
        using var second = TestCompanyProvisioningTests.Client(factory, "sql-owner");
        var responses = await Task.WhenAll(first.PostAsJsonAsync("/api/test-companies", request), second.PostAsJsonAsync("/api/test-companies", request));
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        var results = await Task.WhenAll(responses.Select(x => x.Content.ReadFromJsonAsync<CreateTestCompanyResult>()));
        Assert.Equal(results[0]!.CompanyId, results[1]!.CompanyId);
        Assert.Equal(results[0]!.OperationId, results[1]!.OperationId);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            Assert.Single(await db.TestCompanyProfiles.IgnoreQueryFilters().ToListAsync());
            Assert.Single(await db.CompanyMemberships.Where(x => x.CompanyId == results[0]!.CompanyId).ToListAsync());
        }
        using var restarted = new TestWebApplicationFactory(TimeProvider.System, enabled, sqlServerConnectionString: connection.ConnectionString);
        using var fresh = TestCompanyProvisioningTests.Client(restarted, "sql-owner");
        var selected = await fresh.PostAsJsonAsync("/api/auth/select-company", new { results[0]!.CompanyId });
        Assert.Equal(HttpStatusCode.OK, selected.StatusCode);
        fresh.DefaultRequestHeaders.Add("X-Company-Id", results[0]!.CompanyId.ToString());
        var profile = await fresh.GetFromJsonAsync<TestCompanyProfileDto>($"/api/test-companies/{results[0]!.CompanyId}/profile");
        Assert.Equal(results[0]!.OperationId, profile!.OperationId);
        var repeat = await fresh.PostAsJsonAsync("/api/test-companies", request);
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        Assert.Equal(results[0]!.OperationId, (await repeat.Content.ReadFromJsonAsync<CreateTestCompanyResult>())!.OperationId);
    }
}
