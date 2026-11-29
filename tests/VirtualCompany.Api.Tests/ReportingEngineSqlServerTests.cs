using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class ReportingEngineSqlServerTests
{
    [ApiSqlServerFact]
    public async Task Migration_claim_concurrency_request_uniqueness_and_tenant_artifact_relationship_are_enforced()
    {
        var connection = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable)!)
        {
            InitialCatalog = $"virtualcompany_reporting_test_{Guid.NewGuid():N}",
            MultipleActiveResultSets = false
        };
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlServer(connection.ConnectionString,
            sql => sql.MigrationsAssembly(typeof(VirtualCompany.Persistence.Migrations.Persistence.MigrationAssemblyMarker).Assembly.GetName().Name)).Options;
        var company = Guid.NewGuid(); var otherCompany = Guid.NewGuid(); var actor = Guid.NewGuid(); var runId = Guid.NewGuid();
        var now = new DateTime(2026, 11, 12, 12, 0, 0, DateTimeKind.Utc);
        await using var setup = new VirtualCompanyDbContext(options);
        try
        {
            await setup.Database.MigrateAsync();
            setup.AddRange(new Company(company, "Reporting SQL test"), new Company(otherCompany, "Other company"));
            setup.ReportRuns.Add(CreateRun(runId, "unique-request"));
            await setup.SaveChangesAsync();
            await using var first = new VirtualCompanyDbContext(options);
            await using var second = new VirtualCompanyDbContext(options);
            var a = await first.ReportRuns.IgnoreQueryFilters().SingleAsync(x => x.Id == runId);
            var b = await second.ReportRuns.IgnoreQueryFilters().SingleAsync(x => x.Id == runId);
            Assert.True(a.TryClaim(now, Guid.NewGuid()));
            Assert.True(b.TryClaim(now, Guid.NewGuid()));
            await first.SaveChangesAsync();
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
            second.ChangeTracker.Clear();
            second.ReportRuns.Add(CreateRun(Guid.NewGuid(), "unique-request"));
            await Assert.ThrowsAsync<DbUpdateException>(() => second.SaveChangesAsync());
            second.ChangeTracker.Clear();
            second.ReportArtifacts.Add(new ReportArtifact(Guid.NewGuid(), otherCompany, runId, "json", "wrong.json",
                "application/json", new string('a', 64), [1], now));
            await Assert.ThrowsAsync<DbUpdateException>(() => second.SaveChangesAsync());
            second.ChangeTracker.Clear();
            await using (var transaction = await second.Database.BeginTransactionAsync())
            {
                second.ReportRuns.Add(CreateRun(Guid.NewGuid(), "rolled-back"));
                await second.SaveChangesAsync();
                await transaction.RollbackAsync();
            }
            second.ChangeTracker.Clear();
            Assert.False(await second.ReportRuns.IgnoreQueryFilters().AnyAsync(x => x.IdempotencyKey == "rolled-back"));
            Assert.Contains(await setup.Database.GetAppliedMigrationsAsync(), x => x.EndsWith("_AddSharedReportingEngine"));
        }
        finally { await setup.Database.EnsureDeletedAsync(); }

        ReportRun CreateRun(Guid id, string key) => new(id, company, actor, "test.balance", "test", "Balance",
            key, new string('a', 64), "[]", "manual", now);
    }
}
