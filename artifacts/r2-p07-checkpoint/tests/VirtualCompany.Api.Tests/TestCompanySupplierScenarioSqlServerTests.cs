using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class TestCompanySupplierScenarioSqlServerTests
{
    [ApiSqlServerFact]
    public async Task Concurrent_duplicate_commands_and_restarted_workers_retain_exactly_two_intentional_messages()
    {
        var sql = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable)!)
        { InitialCatalog = $"virtualcompany_supplier_r2p03_{Guid.NewGuid():N}", MultipleActiveResultSets = false }.ConnectionString;
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlServer(sql,
            o => o.MigrationsAssembly(typeof(VirtualCompany.Persistence.Migrations.Persistence.MigrationAssemblyMarker).Assembly.GetName().Name)).Options;
        await using var db = new VirtualCompanyDbContext(options);
        try
        {
            await db.Database.MigrateAsync();
            Guid company, runId;
            using var factory = new SupplierBillFactory(sql);
            {
                var setup = await TestCompanySupplierBillTests.SetupAsync(factory); using var client = setup.Client; company = setup.Company;
                var request = new RunTestCompanySupplierScenarioRequest("duplicate", 1, 0, setup.Request, 1000, "PO-101");
                var results = await Task.WhenAll(TestCompanySupplierScenarioTests.QueueAsync(client, company, request), TestCompanySupplierScenarioTests.QueueAsync(client, company, request));
                runId = results[0].Run.Id; Assert.Equal(runId, results[1].Run.Id);
                factory.Transport.Deliver = false; factory.Transport.LoseResponse = true;
                await Task.WhenAll(TestCompanySupplierBillTests.DispatchAsync(factory, company, runId), TestCompanySupplierBillTests.DispatchAsync(factory, company, runId));
                Assert.Equal(2, factory.Transport.SendCount);
            }
            // Keep fixture-owned database cleanup until all fresh-host assertions finish.
            using var restarted = new SupplierBillFactory(sql);
            {
                await TestCompanySupplierBillTests.DispatchAsync(restarted, company, runId);
                Assert.Equal(0, restarted.Transport.SendCount);
            }
            var steps = await db.TestCompanyRunSteps.IgnoreQueryFilters().Where(x => x.CompanyId == company && x.RunId == runId && x.Key != "observation").ToListAsync();
            Assert.Equal(2, steps.Count);
            Assert.All(steps, x => { Assert.Equal(1, x.Attempts); Assert.Equal("ambiguous", x.Status); });
            Assert.Equal(2, steps.Select(x => x.ExternalMessageId).Distinct().Count());
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}
