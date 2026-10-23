using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class TestCompanySupplierBillSqlServerTests
{
    [ApiSqlServerFact]
    public async Task P03_upgrade_retains_runs_and_concurrent_restart_recovery_never_resends_an_ambiguous_attempt()
    {
        var sql = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable)!)
        { InitialCatalog = $"virtualcompany_supplier_{Guid.NewGuid():N}", MultipleActiveResultSets = false }.ConnectionString;
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlServer(sql,
            o => o.MigrationsAssembly(typeof(VirtualCompany.Persistence.Migrations.Persistence.MigrationAssemblyMarker).Assembly.GetName().Name)).Options;
        await using var db = new VirtualCompanyDbContext(options);
        try
        {
            await db.GetService<IMigrator>().MigrateAsync(db.Database.GetMigrations().Single(x => x.EndsWith("AddTestCompanyPopulationP03")));
            var retainedCompany = new Company(Guid.NewGuid(), "Retained P03 company"); retainedCompany.MarkAsTestCompany();
            var actor = new User(Guid.NewGuid(), "retained-supplier@example.invalid", "Owner", "dev-header", "retained-supplier");
            db.Companies.Add(retainedCompany); db.Users.Add(actor);
            db.CompanyMemberships.Add(new(Guid.NewGuid(), retainedCompany.Id, actor.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            var retainedProfile = new TestCompanyProfile(retainedCompany.Id, Guid.NewGuid(), actor.Id, "retained", new string('0', 64), "{}");
            var retainedRun = new TestCompanyRun(Guid.NewGuid(), retainedCompany.Id, "population", "fictional-services/1", "retained-run", new string('0', 64), "{}", actor.Id, true, "SEK");
            await db.SaveChangesAsync();
            await TestCompanyLegacySqlSeed.ProfileAsync(db, retainedProfile);
            await TestCompanyLegacySqlSeed.RunAsync(db, retainedRun);
            await db.Database.MigrateAsync(); Assert.False(db.Database.HasPendingModelChanges());
            Assert.Equal("retained-run", (await db.TestCompanyRuns.IgnoreQueryFilters().SingleAsync(x => x.Id == retainedRun.Id)).IdempotencyKey);
            Guid company, run;
            using var factory = new SupplierBillFactory(sql);
            {
                var fixture = await TestCompanySupplierBillTests.SetupAsync(factory); using var client = fixture.Client; company = fixture.Company;
                var responses = await Task.WhenAll(TestCompanySupplierBillTests.QueueAsync(client, company, fixture.Request), TestCompanySupplierBillTests.QueueAsync(client, company, fixture.Request));
                Assert.Equal(responses[0].Id, responses[1].Id); run = responses[0].Id;
                factory.Transport.LoseResponse = true; factory.Transport.Deliver = false;
                await Task.WhenAll(TestCompanySupplierBillTests.DispatchAsync(factory, company, run), TestCompanySupplierBillTests.DispatchAsync(factory, company, run));
                Assert.Equal(1, factory.Transport.SendCount);
            }
            using var restarted = new SupplierBillFactory(sql);
            {
                await TestCompanySupplierBillTests.DispatchAsync(restarted, company, run);
                Assert.Equal(0, restarted.Transport.SendCount);
            }
            await using var verification = new VirtualCompanyDbContext(options);
            var input = await verification.TestCompanyRunSteps.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.RunId == run && x.Key == "bill_01");
            Assert.Equal(1, input.Attempts); Assert.NotNull(input.ExternalMessageId); Assert.Equal("ambiguous", input.Status);
            Assert.Single(await verification.CompanyKnowledgeDocuments.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync());
            Assert.Empty(await verification.FinanceBills.IgnoreQueryFilters().Where(x => x.CompanyId == company).ToListAsync());
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}
