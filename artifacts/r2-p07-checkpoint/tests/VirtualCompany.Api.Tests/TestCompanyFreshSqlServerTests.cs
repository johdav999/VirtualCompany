using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
namespace VirtualCompany.Api.Tests;
[Trait("Category","SqlServer")]
public sealed class TestCompanyFreshSqlServerTests
{
 [ApiSqlServerFact]public async Task P06_upgrade_and_concurrent_fresh_creation_recover_on_independent_host(){
  var sql=new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable)!){InitialCatalog=$"virtualcompany_fresh_{Guid.NewGuid():N}",MultipleActiveResultSets=false}.ConnectionString;
  var options=new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlServer(sql,o=>o.MigrationsAssembly(typeof(VirtualCompany.Persistence.Migrations.Persistence.MigrationAssemblyMarker).Assembly.GetName().Name)).Options;await using var db=new VirtualCompanyDbContext(options);
  try{await db.GetService<IMigrator>().MigrateAsync(db.Database.GetMigrations().Single(x=>x.EndsWith("BindCustomerInvoiceSenderP06")));var retained=new Company(Guid.NewGuid(),"Retained P06 company");db.Companies.Add(retained);await db.SaveChangesAsync();await db.Database.MigrateAsync();Assert.True(await db.Companies.AnyAsync(x=>x.Id==retained.Id));Assert.False(db.Database.HasPendingModelChanges());
   using var first=new SupplierBillFactory(sql,sqlRetries:true);var(c,source)=await TestCompanyFreshTests.SetupAsync(first);using var owned=c;var created=await Task.WhenAll(TestCompanyFreshTests.CreateAsync(c,source),TestCompanyFreshTests.CreateAsync(c,source));Assert.Equal(created[0].Id,created[1].Id);Assert.Equal(created[0].NewCompanyId,created[1].NewCompanyId);
   using var restarted=new SupplierBillFactory(sql,sqlRetries:true);using var retry=TestCompanyFreshTests.TargetClient(restarted,source);var recovered=await TestCompanyFreshTests.CreateAsync(retry,source);Assert.Equal(created[0].NewCompanyId,recovered.NewCompanyId);using var target=TestCompanyFreshTests.TargetClient(restarted,recovered.NewCompanyId!.Value);await TestCompanyPopulationTests.DrainAsync(restarted,target,recovered.Population!);Assert.Equal("completed",(await TestCompanyFreshTests.GetAsync(retry,source,recovered.Id)).Status);
   Assert.Equal(2,await db.TestCompanyProfiles.IgnoreQueryFilters().CountAsync());Assert.Single(await db.TestCompanyRuns.IgnoreQueryFilters().Where(x=>x.CompanyId==recovered.NewCompanyId&&x.Kind=="population").ToListAsync());Assert.Empty(await db.MailboxConnections.IgnoreQueryFilters().Where(x=>x.CompanyId==recovered.NewCompanyId).ToListAsync());Assert.All(await db.TestCompanyRunSteps.IgnoreQueryFilters().ToListAsync(),x=>Assert.Equal(0,x.RecoveryCount));
  }finally{await db.Database.EnsureDeletedAsync();}
 }
}
