using System.Net.Http.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class TestCompanyPopulationSqlServerTests
{
    private static string Connection() => new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable)!)
    { InitialCatalog = $"virtualcompany_testcompany_population_{Guid.NewGuid():N}", MultipleActiveResultSets = false }.ConnectionString;
    private static DbContextOptions<VirtualCompanyDbContext> Options(string sql) => new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlServer(sql,
        o => o.MigrationsAssembly(typeof(VirtualCompany.Persistence.Migrations.Persistence.MigrationAssemblyMarker).Assembly.GetName().Name)).Options;

    [ApiSqlServerFact]
    public async Task P02_upgrade_preserves_existing_data_and_concurrent_population_and_workers_do_not_duplicate_baseline()
    {
        var sql = Connection(); var options = Options(sql); await using var db = new VirtualCompanyDbContext(options);
        try
        {
            var p02 = db.Database.GetMigrations().Single(x => x.EndsWith("AddTestCompanyExecutionPolicyP02", StringComparison.Ordinal));
            await db.GetService<IMigrator>().MigrateAsync(p02);
            var retained = new Company(Guid.NewGuid(), "Retained P02 test company"); retained.MarkAsTestCompany();
            var actor = new User(Guid.NewGuid(), "retained-population@example.invalid", "Retained owner", "dev-header", "retained-population");
            db.Companies.Add(retained); db.Users.Add(actor);
            db.CompanyMemberships.Add(new(Guid.NewGuid(), retained.Id, actor.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            var retainedProfile = new TestCompanyProfile(retained.Id, Guid.NewGuid(), actor.Id, "retained", new string('0', 64), "{}");
            var retainedAccount = new FinanceAccount(Guid.NewGuid(), retained.Id, "RETAINED", "Retained account", "asset", "SEK", 123m, DateTime.UtcNow);
            db.FinanceAccounts.Add(retainedAccount); await db.SaveChangesAsync();
            await TestCompanyLegacySqlSeed.ProfileAsync(db, retainedProfile);
            db.TestCompanyActionPolicies.Add(new(retained.Id));
            await db.SaveChangesAsync();
            await db.Database.MigrateAsync(); Assert.False(db.Database.HasPendingModelChanges());
            Assert.Equal(123m, (await db.FinanceAccounts.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == retainedAccount.Id)).OpeningBalance);
            Assert.Single(await db.TestCompanyActionPolicies.IgnoreQueryFilters().ToListAsync());
            using var factory = new TestCompanyPolicyFactory(sql);
            var (first, company) = await TestCompanyPolicyTests.CreateAsync(factory, "population-sql");
            using (first)
            using (var second = TestCompanyProvisioningTests.Client(factory, "population-sql"))
            {
                second.DefaultRequestHeaders.Add("X-Company-Id", company.CompanyId.ToString());
                var responses = await Task.WhenAll(TestCompanyPopulationTests.QueueAsync(first, company.CompanyId), TestCompanyPopulationTests.QueueAsync(second, company.CompanyId));
                Assert.Equal(responses[0].Id, responses[1].Id); var run = responses[0];
                async Task ClaimSameStep() => await factory.ExecuteScopeAsync(async scope =>
                {
                    await scope.ServiceProvider.GetRequiredService<ITestCompanyPopulationDispatcher>().ProcessAsync(new(company.CompanyId, run.Id, "finance_setup"), CancellationToken.None);
                });
                await Task.WhenAll(ClaimSameStep(), ClaimSameStep());
                await Task.WhenAll(TestCompanyPopulationTests.DispatchAsync(factory), TestCompanyPopulationTests.DispatchAsync(factory));
                await TestCompanyPopulationTests.DrainAsync(factory, first, run);
                await using var restarted = new VirtualCompanyDbContext(options);
                Assert.Single(await restarted.TestCompanyRuns.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync());
                Assert.Equal(6, await restarted.FinanceAccounts.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId));
                Assert.Equal(7, await restarted.FinanceBalances.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId));
                Assert.Equal(5, await restarted.FinanceInvoices.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId));
                Assert.Equal(4, await restarted.CompanyOutboxMessages.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId && x.Topic == CompanyOutboxTopics.TestCompanyPopulationRequested));
                Assert.Equal(123m, (await restarted.FinanceAccounts.IgnoreQueryFilters().SingleAsync(x => x.Id == retainedAccount.Id)).OpeningBalance);
                Assert.Equal(run.Id, (await TestCompanyPopulationTests.QueueAsync(first, company.CompanyId)).Id);
                var future = Guid.NewGuid();
                var cashId = TestCompanyPopulationTemplateV1.Id(company.CompanyId, "account:1000");
                await factory.SeedAsync(async data =>
                {
                    data.FinanceTransactions.Add(new FinanceTransaction(future, company.CompanyId, cashId,
                        TestCompanyPopulationTemplateV1.Id(company.CompanyId, "customer:0"), null, null,
                        new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc), "consulting_revenue", 555m, "SEK", "Manual future receipt", "manual-future"));
                    await data.SaveChangesAsync();
                });
                var extra = await TestCompanyPopulationTests.QueueAsync(first, company.CompanyId, TestCompanyPopulationTests.Request("sql-additional") with
                { AdditionalPopulation = true, StartDate = new(2026, 2, 1), EndDate = new(2026, 2, 28) });
                await TestCompanyPopulationTests.DrainAsync(factory, first, extra);
                var closing = await restarted.FinanceBalances.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId && x.AccountId == cashId).OrderByDescending(x => x.AsOfUtc).FirstAsync();
                var movements = await restarted.FinanceTransactions.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId && x.TransactionUtc <= closing.AsOfUtc).Select(x => x.Amount).ToListAsync();
                Assert.Equal(42000m + movements.Sum(), closing.Amount);
                Assert.Equal(555m, (await restarted.FinanceTransactions.IgnoreQueryFilters().SingleAsync(x => x.Id == future)).Amount);
            }
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    [ApiSqlServerFact]
    public async Task SQL_transaction_rolls_back_saved_history_after_interruption_and_fresh_worker_recovers()
    {
        var sql = Connection(); var options = Options(sql); await using var db = new VirtualCompanyDbContext(options);
        try
        {
            using var factory = new TestWebApplicationFactory(TimeProvider.System,
                new Dictionary<string, string?> { ["TestCompanies:CreationEnabled"] = "true" },
                dbInterceptors: [new TestCompanyPopulationTests.CancelAfterPopulationSave()], sqlServerConnectionString: sql);
            var (client, company) = await TestCompanyPolicyTests.CreateAsync(factory, "population-sql-crash");
            using (client)
            {
                var run = await TestCompanyPopulationTests.QueueAsync(client, company.CompanyId);
                await TestCompanyPopulationTests.DispatchAsync(factory); await TestCompanyPopulationTests.DispatchAsync(factory); await TestCompanyPopulationTests.DispatchAsync(factory);
                await Assert.ThrowsAsync<OperationCanceledException>(() => factory.ExecuteScopeAsync(async scope =>
                {
                    await scope.ServiceProvider.GetRequiredService<ITestCompanyPopulationDispatcher>().ProcessAsync(new(company.CompanyId, run.Id, "history"), CancellationToken.None);
                }));
                await using (var restarted = new VirtualCompanyDbContext(options))
                {
                    Assert.Empty(await restarted.FinanceInvoices.IgnoreQueryFilters().Where(x => x.CompanyId == company.CompanyId).ToListAsync());
                    Assert.Equal(6, await restarted.FinanceBalances.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId));
                    Assert.Empty(await restarted.TestCompanyRunRecords.IgnoreQueryFilters().Where(x => x.RunId == run.Id && x.StepKey == "history").ToListAsync());
                    Assert.Equal("running", (await restarted.TestCompanyRunSteps.IgnoreQueryFilters().SingleAsync(x => x.RunId == run.Id && x.Key == "history")).Status);
                }
                await TestCompanyPopulationTests.DrainAsync(factory, client, run);
                var result = (await client.GetFromJsonAsync<TestCompanyRunDto>(TestCompanyPopulationTests.Root(company.CompanyId) + $"/runs/{run.Id}"))!;
                Assert.Equal(2, result.Steps.Single(x => x.Key == "history").Attempts);
                await using var recovered = new VirtualCompanyDbContext(options);
                Assert.Equal(5, await recovered.FinanceInvoices.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId));
                Assert.Equal(7, await recovered.FinanceBalances.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company.CompanyId));
            }
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}
