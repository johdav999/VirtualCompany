using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Application.Companies;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class TestCompanyTemplateSqlServerTests
{
    [ApiSqlServerFact]
    public async Task Upgrade_pins_R1_runs_preserves_records_and_concurrent_workshop_fresh_recovers_after_restart()
    {
        var sql = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable)!)
            { InitialCatalog = "virtualcompany_r2p02_" + Guid.NewGuid().ToString("N"), MultipleActiveResultSets = false }.ConnectionString;
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlServer(sql,
            o => o.MigrationsAssembly(typeof(VirtualCompany.Persistence.Migrations.Persistence.MigrationAssemblyMarker).Assembly.GetName().Name)).Options;
        await using var db = new VirtualCompanyDbContext(options);
        try
        {
            await db.GetService<IMigrator>().MigrateAsync(db.Database.GetMigrations().Single(x => x.EndsWith("AddPopulationRecoveryP07")));
            var company = new Company(Guid.NewGuid(), "Retained R1 company"); company.MarkAsTestCompany();
            var actor = new User(Guid.NewGuid(), "r1-template@example.invalid", "R1 owner", "dev-header", "r1-template");
            db.Companies.Add(company); db.Users.Add(actor);
            db.CompanyMemberships.Add(new(Guid.NewGuid(), company.Id, actor.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            var account = new FinanceAccount(Guid.NewGuid(), company.Id, "RETAINED", "R1 cash", "asset", "SEK", 42000m, DateTime.UtcNow);
            var customer = new FinanceCounterparty(Guid.NewGuid(), company.Id, "Retained R1 customer", "customer");
            var supplier = new FinanceCounterparty(Guid.NewGuid(), company.Id, "Retained R1 supplier", "supplier");
            var invoice = new FinanceInvoice(Guid.NewGuid(), company.Id, customer.Id, "R1-KEEP-INV", DateTime.UtcNow.AddDays(-20), DateTime.UtcNow.AddDays(10), 1250m, "SEK", "draft");
            var bill = new FinanceBill(Guid.NewGuid(), company.Id, supplier.Id, "R1-KEEP-BILL", DateTime.UtcNow.AddDays(-10), DateTime.UtcNow.AddDays(20), 625m, "SEK", "draft");
            db.AddRange(account, customer, supplier, invoice, bill); await db.SaveChangesAsync();
            await TestCompanyLegacySqlSeed.ProfileAsync(db, new(company.Id, Guid.NewGuid(), actor.Id, "r1-template", new string('0', 64), "{}"));
            var run = new TestCompanyRun(Guid.NewGuid(), company.Id, "population", "fictional-services/1", "r1-baseline", new string('1', 64), "{}", actor.Id, true, "SEK");
            run.SetStatus("completed"); await TestCompanyLegacySqlSeed.RunAsync(db, run);
            await db.Database.MigrateAsync();
            Assert.False(db.Database.HasPendingModelChanges());
            var retained = await db.TestCompanyRuns.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == run.Id);
            Assert.Equal(new TestCompanyTemplateRegistry().Resolve("fictional-services/1").Identity.DefinitionHash, retained.DefinitionHash);
            Assert.Equal(0, retained.ExecutionGeneration); Assert.Equal("completed", retained.Status);
            Assert.Equal(42000m, (await db.FinanceAccounts.IgnoreQueryFilters().SingleAsync(x => x.Id == account.Id)).OpeningBalance);
            await using (var reopened = new VirtualCompanyDbContext(options))
            {
                var keptInvoice = await reopened.FinanceInvoices.IgnoreQueryFilters().SingleAsync(x => x.Id == invoice.Id);
                var keptBill = await reopened.FinanceBills.IgnoreQueryFilters().SingleAsync(x => x.Id == bill.Id);
                Assert.Equal((customer.Id, "R1-KEEP-INV", 1250m, "draft"), (keptInvoice.CounterpartyId, keptInvoice.InvoiceNumber, keptInvoice.Amount, keptInvoice.Status));
                Assert.Equal((supplier.Id, "R1-KEEP-BILL", 625m, "draft"), (keptBill.CounterpartyId, keptBill.BillNumber, keptBill.Amount, keptBill.Status));
                Assert.Equal(2, await reopened.FinanceCounterparties.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.Id));
                Assert.Equal(db.Database.GetMigrations(), await reopened.Database.GetAppliedMigrationsAsync());
            }

            using var factory = new SupplierBillFactory(sql, sqlRetries: true);
            var (client, source) = await TestCompanyFreshTests.SetupAsync(factory); using var owner = client;
            var request = TestCompanyFreshTests.Request() with { TemplateVersion = "fictional-workshop/1" };
            var results = await Task.WhenAll(TestCompanyFreshTests.CreateAsync(owner, source, request), TestCompanyFreshTests.CreateAsync(owner, source, request));
            Assert.Equal(results[0].Id, results[1].Id); Assert.Equal(results[0].NewCompanyId, results[1].NewCompanyId);
            using var restarted = new SupplierBillFactory(sql, sqlRetries: true);
            using var retry = TestCompanyFreshTests.TargetClient(restarted, source);
            var recovered = await TestCompanyFreshTests.CreateAsync(retry, source, request);
            Assert.Equal(results[0].NewCompanyId, recovered.NewCompanyId);
            using var target = TestCompanyFreshTests.TargetClient(restarted, recovered.NewCompanyId!.Value);
            await TestCompanyPopulationTests.DrainAsync(restarted, target, recovered.Population!);
            Assert.Equal("completed", (await TestCompanyFreshTests.GetAsync(retry, source, recovered.Id)).Status);
            Assert.Single(await db.TestCompanyRuns.IgnoreQueryFilters().Where(x => x.CompanyId == recovered.NewCompanyId && x.IsBaseline).ToListAsync());
            Assert.Equal(8, await db.FinanceInvoices.IgnoreQueryFilters().CountAsync(x => x.CompanyId == recovered.NewCompanyId));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}
