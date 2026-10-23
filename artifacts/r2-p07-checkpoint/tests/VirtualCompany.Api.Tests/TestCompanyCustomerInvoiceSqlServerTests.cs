using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Api.Tests;
[Trait("Category", "SqlServer")]
public sealed class TestCompanyCustomerInvoiceSqlServerTests
{
    [ApiSqlServerFact] public async Task P05_upgrade_and_independent_worker_recovery_preserve_unique_drafts_numbers_and_submission() {
        var sql=new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable)!) {InitialCatalog=$"virtualcompany_customer_{Guid.NewGuid():N}",MultipleActiveResultSets=false}.ConnectionString;
        var options=new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlServer(sql,o=>o.MigrationsAssembly(typeof(VirtualCompany.Persistence.Migrations.Persistence.MigrationAssemblyMarker).Assembly.GetName().Name)).Options;
        await using var schema=new VirtualCompanyDbContext(options);
        try {
            await schema.GetService<IMigrator>().MigrateAsync(schema.Database.GetMigrations().Single(x=>x.EndsWith("AddTestCompanySupplierSubmissionP05")));
            var retained=new Company(Guid.NewGuid(),"Retained P05 company"); schema.Companies.Add(retained); await schema.SaveChangesAsync();
            await schema.Database.MigrateAsync(); Assert.True(await schema.Companies.AnyAsync(x=>x.Id==retained.Id));
            using var first=new SupplierBillFactory(sql,interceptors:[new InterruptDraftCheckpoint()],sqlRetries:true);
            var (client,company,p)=await TestCompanyCustomerInvoiceTests.SetupAsync(first); using var owned=client; p=p with {Count=1};
            var concurrent=await Task.WhenAll(TestCompanyCustomerInvoiceTests.QueueAsync(client,company,p),TestCompanyCustomerInvoiceTests.QueueAsync(client,company,p)); Assert.Equal(concurrent[0].Id,concurrent[1].Id);
            await Assert.ThrowsAsync<OperationCanceledException>(()=>TestCompanyCustomerInvoiceTests.DispatchAsync(first,company,concurrent[0].Id));
            using var restarted=new SupplierBillFactory(sql,sqlRetries:true);
            await TestCompanyCustomerInvoiceTests.DispatchAsync(restarted,company,concurrent[0].Id);
            Assert.Single(await schema.CustomerInvoiceDrafts.IgnoreQueryFilters().Where(x=>x.CompanyId==company).ToListAsync());
            await TestCompanyCustomerInvoiceTests.PrepareAsync(first,client,company);
            p=p with {IdempotencyKey="sql-delivery",TaxRuleKey="se_domestic_sales_25",TaxClassification="standard_goods_or_services",TaxEvidence="operator_classified_domestic_standard_25"};
            p=await TestCompanyCustomerInvoiceTests.DeliveryRequestAsync(client,company,p); var run=await TestCompanyCustomerInvoiceTests.QueueAsync(client,company,p);
            await TestCompanyCustomerInvoiceTests.DispatchAsync(first,company,run.Id);
            var state=await TestCompanyCustomerInvoiceTests.StateAsync(client,company,run.Id);await TestCompanyCustomerInvoiceTests.ApproveAsync(client,company,state.Steps.Single().Records.Single(x=>x.RecordType=="approval_request").RecordId);
            await TestCompanyCustomerInvoiceTests.DispatchAsync(first,company,run.Id);
            await first.ExecuteScopeAsync(async sp=>{using var tenant=sp.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(company);var db=sp.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();var artifact=await db.CustomerInvoiceRenderedArtifacts.IgnoreQueryFilters().SingleAsync(x=>x.CompanyId==company);await sp.ServiceProvider.GetRequiredService<ICustomerInvoiceDeliveryDispatcher>().RenderAsync(company,artifact.Id,default);});
            await TestCompanyCustomerInvoiceTests.DispatchAsync(first,company,run.Id);
            var email=await schema.CustomerInvoiceEmailDeliveries.IgnoreQueryFilters().SingleAsync(x=>x.CompanyId==company);
            first.Transport.LoseResponse=true;
            Task Deliver(SupplierBillFactory f)=>f.ExecuteScopeAsync(async sp=>{using var tenant=sp.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(company);await sp.ServiceProvider.GetRequiredService<ICustomerInvoiceDeliveryDispatcher>().DeliverAsync(company,email.Id,default);});
            await Task.WhenAll(Deliver(first),Deliver(first)); await Deliver(restarted);
            Assert.Equal(1,first.Transport.SendCount);Assert.Equal(0,restarted.Transport.SendCount); await schema.Entry(email).ReloadAsync(); Assert.Equal("reconciliation_required",email.Status);Assert.Equal(1,email.Attempts);Assert.Equal(p.SenderConnectionId,email.SenderConnectionId);
            Assert.Single(await schema.IssuedStatutoryDocuments.IgnoreQueryFilters().Where(x=>x.CompanyId==company).ToListAsync());
            Assert.Single(await schema.StatutoryDocumentNumberAllocations.IgnoreQueryFilters().Where(x=>x.CompanyId==company).ToListAsync());
        } finally {await schema.Database.EnsureDeletedAsync();}
    }
    private sealed class InterruptDraftCheckpoint:SaveChangesInterceptor {
        private int fired;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData e,InterceptionResult<int> result,CancellationToken ct=default) {
            if(e.Context!.ChangeTracker.Entries<TestCompanyRunRecord>().Any(x=>x.State==EntityState.Added&&x.Entity.RecordType=="customer_invoice_draft")&&Interlocked.Exchange(ref fired,1)==0)throw new OperationCanceledException("Crash after draft commit");return ValueTask.FromResult(result);
        }
    }
}
