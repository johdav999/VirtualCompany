using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class TestCompanyExecutionGenerationSqlServerTests
{
    [ApiSqlServerFact]
    public async Task R1_upgrade_retains_history_and_legacy_jobs_and_serializes_generation_leases_with_fencing()
    {
        var sql = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable)!)
        { InitialCatalog = $"virtualcompany_r2_execution_{Guid.NewGuid():N}", MultipleActiveResultSets = false }.ConnectionString;
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlServer(sql,
            o => o.MigrationsAssembly(typeof(VirtualCompany.Persistence.Migrations.Persistence.MigrationAssemblyMarker).Assembly.GetName().Name)).Options;
        await using var db = new VirtualCompanyDbContext(options);
        try
        {
            var previous = db.Database.GetMigrations().Single(x => x.EndsWith("AddPopulationRecoveryP07"));
            await db.GetService<IMigrator>().MigrateAsync(previous);
            var company = new Company(Guid.NewGuid(), "Retained R1 company"); company.MarkAsTestCompany();
            var actor = new User(Guid.NewGuid(), "r2-sql@example.invalid", "R2 owner", "dev-header", "r2-sql");
            db.Companies.Add(company); db.Users.Add(actor);
            db.CompanyMemberships.Add(new(Guid.NewGuid(), company.Id, actor.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            var account = new FinanceAccount(Guid.NewGuid(), company.Id, "KEEP", "Retained cash", "asset", "SEK", 123m, DateTime.UtcNow);
            db.FinanceAccounts.Add(account); await db.SaveChangesAsync();
            var profile = new TestCompanyProfile(company.Id, Guid.NewGuid(), actor.Id, "retained", new string('0', 64), "{}");
            var run = new TestCompanyRun(Guid.NewGuid(), company.Id, "population", "fictional-services/1", "old-run", new string('0', 64), "{}", actor.Id, true, "SEK");
            await TestCompanyLegacySqlSeed.ProfileAsync(db, profile);
            await TestCompanyLegacySqlSeed.RunAsync(db, run);
            var jobId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT company_outbox_messages (Id,CompanyId,Topic,MessageType,PayloadJson,OccurredUtc,CreatedUtc,AvailableUtc,Status,AttemptCount)
                VALUES ({jobId},{company.Id},N'company.test_population.requested',N'legacy',{"{}"},SYSUTCDATETIME(),SYSUTCDATETIME(),SYSUTCDATETIME(),N'pending',0)
                """);
            await db.Database.MigrateAsync();
            Assert.False(db.Database.HasPendingModelChanges());
            Assert.Equal(0, (await db.TestCompanyProfiles.IgnoreQueryFilters().SingleAsync()).ExecutionGeneration);
            Assert.Equal("active", (await db.TestCompanyProfiles.IgnoreQueryFilters().SingleAsync()).ExecutionLifecycle);
            Assert.Equal(0, (await db.TestCompanyRuns.IgnoreQueryFilters().SingleAsync()).ExecutionGeneration);
            Assert.Equal(0, (await db.CompanyOutboxMessages.IgnoreQueryFilters().SingleAsync(x => x.Id == jobId)).ExecutionGeneration);
            Assert.Equal(123m, (await db.FinanceAccounts.IgnoreQueryFilters().SingleAsync()).OpeningBalance);

            using var factory = new TestCompanyPolicyFactory(sql);
            var active = 0; var maximum = 0;
            async Task Worker()
            {
                using var scope = factory.Services.CreateScope();
                await scope.ServiceProvider.GetRequiredService<ITestCompanyExecutionBoundary>().ExecuteAsync(new(company.Id, 0, actor.Id, "same-work"), "generation", async ct =>
                {
                    var current = Interlocked.Increment(ref active); maximum = Math.Max(maximum, current);
                    await Task.Delay(200, ct); Interlocked.Decrement(ref active);
                }, default);
            }
            await Task.WhenAll(Worker(), Worker()); Assert.Equal(1, maximum);
            using var fenceScope = factory.Services.CreateScope();
            var boundary = fenceScope.ServiceProvider.GetRequiredService<ITestCompanyExecutionBoundary>();
            await boundary.ExecuteAsync(new(company.Id, 0, actor.Id, "fence-during-work"), "generation", async ct =>
            {
                await boundary.FenceAsync(company.Id, 0, actor.Id, ct);
                using var writer = factory.Services.CreateScope();
                var data = writer.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
                data.FinanceAccounts.Add(new FinanceAccount(Guid.NewGuid(), company.Id, "DENY", "Obsolete work", "asset", "SEK", 0, DateTime.UtcNow));
                await Assert.ThrowsAsync<TestCompanyException>(() => data.SaveChangesAsync(ct));
            }, default);
            await using var restarted = new VirtualCompanyDbContext(options);
            Assert.Equal("fenced", (await restarted.TestCompanyProfiles.IgnoreQueryFilters().SingleAsync()).ExecutionLifecycle);
            Assert.Equal(123m, (await restarted.FinanceAccounts.IgnoreQueryFilters().SingleAsync()).OpeningBalance);
            Assert.Equal(3, await restarted.TestCompanyExecutionAttempts.IgnoreQueryFilters().CountAsync(x => x.State == "completed"));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}
