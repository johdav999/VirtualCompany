using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class TestCompanyPolicySqlServerTests
{
    [ApiSqlServerFact]
    public async Task P01_upgrade_preserves_profile_and_serializes_competing_policy_updates()
    {
        var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable)!)
        { InitialCatalog = $"virtualcompany_testcompany_policy_{Guid.NewGuid():N}", MultipleActiveResultSets = false };
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlServer(connection.ConnectionString,
            sql => sql.MigrationsAssembly(typeof(VirtualCompany.Persistence.Migrations.Persistence.MigrationAssemblyMarker).Assembly.GetName().Name)).Options;
        await using var db = new VirtualCompanyDbContext(options);
        try
        {
            var p01 = db.Database.GetMigrations().Single(x => x.EndsWith("AddPersistentTestCompanyP01", StringComparison.Ordinal));
            await db.GetService<IMigrator>().MigrateAsync(p01);
            var company = new Company(Guid.NewGuid(), "Retained P01 company"); company.MarkAsTestCompany();
            var user = new User(Guid.NewGuid(), "policy-sql@example.invalid", "SQL owner", "dev-header", "policy-sql");
            var profile = new TestCompanyProfile(company.Id, Guid.NewGuid(), user.Id, "retained-key", new string('0', 64), "{}");
            db.Users.Add(user); db.Companies.Add(company);
            db.CompanyMemberships.Add(new CompanyMembership(Guid.NewGuid(), company.Id, user.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            await db.SaveChangesAsync();
            await TestCompanyLegacySqlSeed.ProfileAsync(db, profile);
            await db.Database.MigrateAsync();
            Assert.Equal(profile.OperationId, (await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().SingleAsync()).OperationId);
            Assert.Empty(await db.TestCompanyActionPolicies.IgnoreQueryFilters().ToListAsync());
            Assert.False(db.Database.HasPendingModelChanges());
            using var factory = new TestCompanyPolicyFactory(connection.ConnectionString);
            using var first = TestCompanyProvisioningTests.Client(factory, "policy-sql");
            using var second = TestCompanyProvisioningTests.Client(factory, "policy-sql");
            first.DefaultRequestHeaders.Add("X-Company-Id", company.Id.ToString());
            second.DefaultRequestHeaders.Add("X-Company-Id", company.Id.ToString());
            var request = new UpdateTestCompanyPolicyRequest(0, [], [], []);
            var responses = await Task.WhenAll(first.PutAsJsonAsync($"/api/test-companies/{company.Id}/policy", request),
                second.PutAsJsonAsync($"/api/test-companies/{company.Id}/policy", request));
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict);
            var policy = await first.GetFromJsonAsync<TestCompanyPolicyDto>($"/api/test-companies/{company.Id}/policy");
            Assert.Equal(1, policy!.Revision);
            Assert.False(policy.EmailReady);
            await using var reloaded = new VirtualCompanyDbContext(options);
            Assert.Equal(1, (await reloaded.TestCompanyActionPolicies.IgnoreQueryFilters().SingleAsync()).Revision);
            Assert.Equal(profile.OperationId, (await reloaded.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().SingleAsync()).OperationId);
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}
