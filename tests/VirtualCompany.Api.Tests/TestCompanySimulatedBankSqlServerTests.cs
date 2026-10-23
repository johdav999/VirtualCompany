using System.Net.Http.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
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
            var clock=new PaymentFeedClock();
            using var factory = new TestCompanyPolicyFactory(sql,clock);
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

            var (paymentClient, paymentCompany) = await TestCompanyPolicyTests.CreateAsync(factory, "p04-sql-payment-owner"); using var paymentOwner = paymentClient;
            var paymentAccount = await TestCompanySimulatedBankTests.SeedAccountAsync(factory, paymentCompany.CompanyId);
            var paymentBinding = await TestCompanySimulatedBankTests.ConfigureAsync(paymentOwner, paymentCompany.CompanyId, paymentAccount);
            var batch = await TestCompanySimulatedBankTests.ApprovedBatchAsync(factory, paymentCompany.CompanyId);
            Guid executionId;
            using (var enqueue = factory.Services.CreateScope()) {
                var queued = await enqueue.ServiceProvider.GetRequiredService<IPaymentBatchExecutionService>().QueueAsync(new(paymentCompany.CompanyId, batch.Summary.Id,
                    batch.Summary.Version, paymentBinding.Id, paymentAccount, "sql-payment", await TestCompanySimulatedBankTests.ActorAsync(enqueue.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>(), paymentCompany.CompanyId)), default);
                executionId = queued.Id;
            }
            async Task Worker() { using var worker = factory.Services.CreateScope(); await worker.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>().DispatchPendingAsync(default); }
            await Task.WhenAll(Worker(), Worker());
            clock.AdvanceTo(batch.Summary.PlannedExecutionDate);
            await TestCompanySimulatedBankTests.RunFeedAsync(factory);
            await using var final = new VirtualCompanyDbContext(options);
            Assert.Equal("provider_completed", (await final.PaymentBatchExecutions.IgnoreQueryFilters().SingleAsync(x => x.Id == executionId)).Status);
            Assert.Single(await final.Set<SimulatedBankPayment>().IgnoreQueryFilters().Where(x => x.CompanyId == paymentCompany.CompanyId).ToListAsync());
            Assert.Single(await final.BankTransactions.IgnoreQueryFilters().Where(x => x.CompanyId == paymentCompany.CompanyId).ToListAsync());
            var secondAccount=Guid.NewGuid();
            await factory.SeedAsync(async context=>{var first=await context.CompanyBankAccounts.IgnoreQueryFilters().SingleAsync(x=>x.Id==paymentAccount);context.Add(new CompanyBankAccount(secondAccount,paymentCompany.CompanyId,first.FinanceAccountId,"Second SQL simulation account","Simulated bank","•••• 1940","SEK"));await context.SaveChangesAsync();});
            var secondBinding=await TestCompanySimulatedBankTests.ConfigureAsync(paymentOwner,paymentCompany.CompanyId,secondAccount);
            Assert.NotEqual(paymentBinding.Id,secondBinding.Id);
            Assert.Equal(2,await final.BankConnections.IgnoreQueryFilters().Where(x=>x.CompanyId==paymentCompany.CompanyId).Select(x=>x.InstitutionId).Distinct().CountAsync());
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}

