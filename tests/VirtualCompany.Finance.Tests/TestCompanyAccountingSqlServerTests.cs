using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Finance.Tests;

[Trait("Category", "SqlServer")]
public sealed class TestCompanyAccountingSqlServerTests
{
    [SqlServerFact]
    public async Task Upgrade_preserves_R1_company_and_binding_revision_prevents_lost_revocation()
    {
        var sql = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(SqlServerFactAttribute.ConnectionVariable)!)
        { InitialCatalog = $"virtualcompany_r2_p05_{Guid.NewGuid():N}", MultipleActiveResultSets = false }.ConnectionString;
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlServer(sql,
            x => x.MigrationsAssembly(typeof(VirtualCompanyDbContextFactory).Assembly.GetName().Name)).Options;
        await using var db = new VirtualCompanyDbContext(options);
        try
        {
            await db.GetService<IMigrator>().MigrateAsync("20261014063043_AddTestCompanyTemplateDefinitionsR2P02");
            var actor = Guid.NewGuid(); var company = Guid.NewGuid();
            var c = new Company(company, "Retained test company"); c.MarkAsTestCompany();
            db.AddRange(c, new User(actor, "sql-p05@example.invalid", "Owner", "test", "p05"),
                new FinanceAccount(Guid.NewGuid(), company, "1930", "Retained bank", "asset", "SEK", 123m, DateTime.UtcNow));
            await db.SaveChangesAsync();
            // Seed the actual old schema. The current EF profile also maps P08's
            // ActiveResetId, which deliberately does not exist at this checkpoint.
            var profile = new TestCompanyProfile(company, Guid.NewGuid(), actor, "p05-legacy", "hash", "{}");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT test_company_profiles (CompanyId, OperationId, CreatedByUserId, IdempotencyKey, RequestFingerprint, OnboardingResultJson, ProfileVersion, CreatedUtc)
                VALUES ({profile.CompanyId}, {profile.OperationId}, {profile.CreatedByUserId}, {profile.IdempotencyKey}, {profile.RequestFingerprint}, {profile.OnboardingResultJson}, {profile.ProfileVersion}, {profile.CreatedUtc})
                """);
            await db.Database.MigrateAsync();
            Assert.False(db.Database.HasPendingModelChanges());
            var upgraded = await db.TestCompanyProfiles.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company);
            Assert.Equal(profile.OperationId, upgraded.OperationId);
            Assert.Equal(0, upgraded.ExecutionGeneration);
            Assert.Null(upgraded.ActiveResetId);
            Assert.Equal(123m, (await db.FinanceAccounts.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company)).OpeningBalance);
            var binding = new TestCompanyAccountingBinding(company);
            binding.Bind(Guid.NewGuid(), "12345", "TEST-ORG", "https://api.fortnox.se/3/", new string('a', 64), new string('b', 64),
                "controlled-sql-evidence", 0, actor, DateTime.UtcNow);
            db.Add(binding); await db.SaveChangesAsync();
            await using var first = new VirtualCompanyDbContext(options);
            await using var second = new VirtualCompanyDbContext(options);
            var a = await first.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company);
            var b = await second.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company);
            a.Revoke(); b.Revoke(); await first.SaveChangesAsync();
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
            await using var restarted = new VirtualCompanyDbContext(options);
            var retained = await restarted.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company);
            Assert.True(retained.Revoked); Assert.Equal(2, retained.Revision); Assert.Equal("12345", retained.OrganisationId);
            Assert.Empty(await restarted.Set<TestCompanyAccountingBinding>().IgnoreQueryFilters().Where(x => x.CompanyId == Guid.Empty).ToListAsync());
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}
