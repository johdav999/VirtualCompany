using System.Net.Http.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class TestCompanySimulatedBankSqlServerTests
{
    [ApiSqlServerFact]
    public async Task Upgrade_preserves_R1_and_concurrent_inputs_restart_and_fenced_retirement_are_durable()
    {
        var sql = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable)!) {
            InitialCatalog = $"virtualcompany_r2_bank_{Guid.NewGuid():N}", MultipleActiveResultSets = false }.ConnectionString;
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlServer(sql, o => o.MigrationsAssembly(typeof(VirtualCompany.Persistence.Migrations.Persistence.MigrationAssemblyMarker).Assembly.GetName().Name)).Options;
        await using var db = new VirtualCompanyDbContext(options);
        try {
            await db.GetService<IMigrator>().MigrateAsync(db.Database.GetMigrations().Single(x => x.EndsWith("AddTestCompanyExecutionGenerationR2P01")));
            var retained = new Company(Guid.NewGuid(), "Retained ordinary company"); db.Add(retained); await db.SaveChangesAsync();
            var oldCompany = new Company(Guid.NewGuid(), "Retained R1 test company"); oldCompany.MarkAsTestCompany();
            var oldActor = new User(Guid.NewGuid(), "retained-r1@example.invalid", "Retained R1 owner", "dev-header", "retained-r1");
            db.AddRange(oldCompany, oldActor); await db.SaveChangesAsync();
            await TestCompanyLegacySqlSeed.ProfileAsync(db, new TestCompanyProfile(oldCompany.Id, Guid.NewGuid(), oldActor.Id, "retained-profile", new string('a',64), "{}"));
            await TestCompanyLegacySqlSeed.RunAsync(db, new TestCompanyRun(Guid.NewGuid(), oldCompany.Id, "population", "fictional-services/1", "retained-run", new string('a',64), "{}", oldActor.Id, true, "SEK"));
            await db.Database.MigrateAsync();
            Assert.Equal("fictional-services/1", (await db.TestCompanyRuns.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == oldCompany.Id)).TemplateVersion);
            Assert.True(await db.Companies.AnyAsync(x => x.Id == retained.Id && !x.IsTestCompany));
            using var factory = new TestCompanyPolicyFactory(sql);
            var (client, created) = await TestCompanyPolicyTests.CreateAsync(factory, "p04-sql-owner"); using var owner = client;
            var c = created.CompanyId; var account = await TestCompanySimulatedBankTests.SeedAccountAsync(factory, c);
            var binding = await TestCompanySimulatedBankTests.ConfigureAsync(owner, c, account);
            var input = new SimulatedBankInput("sql-receipt", 99m, "SEK", DateTime.UtcNow.Date, "SQL-1", "Fictional customer");
            var request = new InsertSimulatedBankInputsRequest(binding.Id, 0, [input]);
            var responses = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => owner.PostAsJsonAsync(TestCompanySimulatedBankTests.Root(c) + "/transactions", request)));
            foreach (var response in responses) Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            await using (var restarted = new VirtualCompanyDbContext(options)) {
                Assert.Single(await restarted.Set<SimulatedBankTransaction>().IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
                Assert.Equal(binding.Fingerprint, (await restarted.Set<SimulatedBankBinding>().IgnoreQueryFilters().SingleAsync(x => x.CompanyId == c)).Fingerprint);
            }
            using var scope = factory.Services.CreateScope(); var data = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var actor = await TestCompanySimulatedBankTests.ActorAsync(data, c); var envelope = new VirtualCompany.Shared.Contracts.Companies.TestCompanyExecutionEnvelope(c, 0, actor, "reset");
            var participant = scope.ServiceProvider.GetServices<ITestCompanyResetParticipant>().Single(x => x.Key == "finance.simulated-bank");
            Assert.True((await participant.PreviewAsync(envelope, default)).Supported);
            await Assert.ThrowsAsync<TestCompanyException>(() => participant.RestoreAsync(envelope, Guid.NewGuid(), "retire_simulated_bindings", default));
            await scope.ServiceProvider.GetRequiredService<ITestCompanyExecutionBoundary>().FenceAsync(c, 0, actor, default);
            var reset = Guid.NewGuid(); await participant.RestoreAsync(envelope, reset, "retire_simulated_bindings", default);
            await participant.RecoverAsync(envelope, reset, "retire_simulated_bindings", default);
            data.ChangeTracker.Clear(); var retired = await data.Set<SimulatedBankBinding>().IgnoreQueryFilters().SingleAsync(x => x.CompanyId == c);
            Assert.Equal(reset, retired.ResetId); Assert.NotNull(retired.RevokedUtc);
            Assert.Single(await data.Set<SimulatedBankTransaction>().IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
            Assert.True(await data.BankConnectionAuditEvents.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == c));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}

