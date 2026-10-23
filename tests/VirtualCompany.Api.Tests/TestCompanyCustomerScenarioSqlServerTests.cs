using System.Net;
using System.Net.Http.Json;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class TestCompanyCustomerScenarioSqlServerTests
{
    [ApiSqlServerFact]
    public async Task Concurrent_claims_rollback_and_restarted_worker_preserve_unique_receipts_and_postings()
    {
        var sql = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable)!)
        { InitialCatalog = $"virtualcompany_r2_customer_{Guid.NewGuid():N}", MultipleActiveResultSets = false }.ConnectionString;
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlServer(sql,
            o => o.MigrationsAssembly(typeof(VirtualCompany.Persistence.Migrations.Persistence.MigrationAssemblyMarker).Assembly.GetName().Name)).Options;
        await using var schema = new VirtualCompanyDbContext(options);
        try
        {
            await schema.Database.MigrateAsync();
            var feedAcknowledgement = new InterruptFeedCommitAcknowledgement();
            using var first = new SupplierBillFactory(sql, interceptors: [new TestCompanyCustomerScenarioTests.InterruptReceiptCheckpoint(), feedAcknowledgement], sqlRetries: true);
            var (client, c, invoice, binding) = await TestCompanyCustomerScenarioTests.SetupAsync(first); using var owner = client;
            var p = await TestCompanyCustomerScenarioTests.ExactRequestAsync(owner, c, invoice, binding);
            var requests = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => owner.PostAsJsonAsync(TestCompanyCustomerScenarioTests.Root(c), p)));
            Assert.Contains(requests, x => x.StatusCode == HttpStatusCode.Accepted);
            Assert.All(requests, x => Assert.True(x.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.Conflict));
            var run = await TestCompanyCustomerScenarioTests.QueueAsync(owner, c, p);
            Assert.Single(await schema.Set<SimulatedBankTransaction>().IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
            await TestCompanyCustomerScenarioTests.DispatchAsync(first, c, run.Id);
            feedAcknowledgement.Enabled = true;
            await TestCompanySimulatedBankTests.RunFeedAsync(first);
            Assert.True(feedAcknowledgement.ClaimInterrupted); Assert.True(feedAcknowledgement.PageInterrupted);
            await Assert.ThrowsAsync<OperationCanceledException>(() => TestCompanyCustomerScenarioTests.DispatchAsync(first, c, run.Id));
            Assert.Empty(await schema.Payments.IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
            Assert.Empty(await schema.PaymentAllocations.IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
            using var restarted = new SupplierBillFactory(sql, sqlRetries: true);
            async Task CompetingWorker()
            {
                try { await TestCompanyCustomerScenarioTests.DispatchAsync(restarted, c, run.Id); }
                catch (TestCompanyException ex) when (ex.Code == "test_company_execution_busy") { }
            }
            await Task.WhenAll(CompetingWorker(), CompetingWorker());
            await TestCompanyCustomerScenarioTests.DispatchAsync(restarted, c, run.Id);
            await TestCompanySimulatedBankTests.RunFeedAsync(restarted);
            schema.ChangeTracker.Clear();
            Assert.Single(await schema.Payments.IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
            Assert.Single(await schema.PaymentAllocations.IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
            Assert.Single(await schema.BankTransactions.IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
            Assert.Single(await schema.TestCompanyRuns.IgnoreQueryFilters().Where(x => x.CompanyId == c && x.Kind == "customer_receipt_scenario").ToListAsync());
            var bank = await schema.BankTransactions.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == c);
            Assert.Equal(100, bank.ReconciledAmount);
            Assert.Single(await schema.BankTransactionCashLedgerLinks.IgnoreQueryFilters().Where(x => x.CompanyId == c).ToListAsync());
            var result = (await owner.GetFromJsonAsync<TestCompanyCustomerScenarioRunDto>(TestCompanyCustomerScenarioTests.Root(c) + "/" + run.Id))!;
            Assert.Equal(150, result.RemainingBalance); Assert.Equal("completed", result.Status);
            Assert.Equal(0, first.Transport.SendCount); Assert.Equal(0, restarted.Transport.SendCount);
        }
        finally { await schema.Database.EnsureDeletedAsync(); }
    }

    private sealed class InterruptFeedCommitAcknowledgement : DbTransactionInterceptor
    {
        public bool Enabled;
        public bool ClaimInterrupted;
        public bool PageInterrupted;
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken ct = default)
        {
            if (!Enabled || eventData.Context is not VirtualCompanyDbContext db || !db.ChangeTracker.Entries<BankFeedCheckpoint>().Any()) return Task.CompletedTask;
            if (!ClaimInterrupted && !db.ChangeTracker.Entries<BankFeedRawSourceObject>().Any())
            { ClaimInterrupted = true; throw new TimeoutException("Lost feed claim commit acknowledgement."); }
            if (!PageInterrupted && db.ChangeTracker.Entries<BankFeedRawSourceObject>().Any(x => x.Entity.SourceKind == "transactions"))
            { PageInterrupted = true; throw new TimeoutException("Lost feed page commit acknowledgement."); }
            return Task.CompletedTask;
        }
    }
}
