using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;
namespace VirtualCompany.Api.Tests;
public sealed class TestCompanyFreshTests
{
 internal static string Root(Guid source)=>$"/api/test-companies/{source}/fresh-companies";
 internal static CreateFreshTestCompanyRequest Request()=>new("fresh-1","Fresh fictional company","fictional-services/1",73,"small",new(2026,1,1),new(2026,1,31),true);
 internal static async Task<(HttpClient Client,Guid Source)> SetupAsync(TestWebApplicationFactory f){var(c,company)=await TestCompanyPolicyTests.CreateAsync(f,"fresh-owner");return(c,company.CompanyId);}
 internal static async Task<FreshTestCompanyOperationDto> CreateAsync(HttpClient c,Guid source,CreateFreshTestCompanyRequest? p=null){var response=await c.PostAsJsonAsync(Root(source),p??Request());Assert.True(response.StatusCode==HttpStatusCode.Accepted,await response.Content.ReadAsStringAsync());return(await response.Content.ReadFromJsonAsync<FreshTestCompanyOperationDto>())!;}
 internal static async Task<FreshTestCompanyOperationDto> GetAsync(HttpClient c,Guid source,Guid op)=>(await c.GetFromJsonAsync<FreshTestCompanyOperationDto>(Root(source)+$"/{op}"))!;
 internal static HttpClient TargetClient(TestWebApplicationFactory f,Guid target){var c=TestCompanyProvisioningTests.Client(f,"fresh-owner");c.DefaultRequestHeaders.Add("X-Company-Id",target.ToString());return c;}
 [Fact]public async Task Fresh_company_recovers_identity_populates_and_preserves_source_without_copying_execution_state(){
  using var f=new SupplierBillFactory();var(c,source)=await SetupAsync(f);using var owned=c;
  var old=await TestCompanyPopulationTests.QueueAsync(c,source);await TestCompanyPopulationTests.DrainAsync(f,c,old);
  var sender=await TestCompanyPolicyTests.SeedSenderAsync(f,source,MailboxProvider.StandardEmail);await TestCompanyPolicyTests.ConfigureAsync(c,source,new(0,[TestCompanyEmailActions.Send],["receiver@example.invalid"],[sender]));
  var originalIds=await f.ExecuteDbContextAsync(db=>db.FinanceInvoices.IgnoreQueryFilters().Where(x=>x.CompanyId==source).Select(x=>x.Id).ToListAsync());
  var op=await CreateAsync(c,source);Assert.NotNull(op.NewCompanyId);Assert.NotEqual(source,op.NewCompanyId);Assert.NotNull(op.Population);
  var replay=await CreateAsync(c,source);Assert.Equal(op.Id,replay.Id);Assert.Equal(op.NewCompanyId,replay.NewCompanyId);Assert.Equal(op.Population!.Id,replay.Population!.Id);
  using var target=TargetClient(f,op.NewCompanyId!.Value);await TestCompanyPopulationTests.DrainAsync(f,target,op.Population);
  var complete=await GetAsync(c,source,op.Id);Assert.Equal("completed",complete.Status);
  var policy=await target.GetFromJsonAsync<TestCompanyPolicyDto>($"/api/test-companies/{op.NewCompanyId}/policy");Assert.False(policy!.EmailReady);Assert.Empty(policy.ApprovedConnections);Assert.Empty(policy.ApprovedRecipients);
  await f.SeedAsync(async db=>{Assert.Equal(originalIds.Order(),(await db.FinanceInvoices.IgnoreQueryFilters().Where(x=>x.CompanyId==source).Select(x=>x.Id).ToListAsync()).Order());Assert.Single(await db.MailboxConnections.IgnoreQueryFilters().Where(x=>x.CompanyId==source).ToListAsync());Assert.Empty(await db.MailboxConnections.IgnoreQueryFilters().Where(x=>x.CompanyId==op.NewCompanyId).ToListAsync());Assert.Empty(await db.ApprovalRequests.IgnoreQueryFilters().Where(x=>x.CompanyId==op.NewCompanyId).ToListAsync());Assert.Single(await db.CompanyMemberships.IgnoreQueryFilters().Where(x=>x.CompanyId==op.NewCompanyId).ToListAsync());Assert.DoesNotContain(await db.FinanceInvoices.IgnoreQueryFilters().Where(x=>x.CompanyId==op.NewCompanyId).Select(x=>x.Id).ToListAsync(),x=>originalIds.Contains(x));});
  Assert.Equal(HttpStatusCode.Conflict,(await c.PostAsJsonAsync(Root(source),Request()with{Name="Different"})).StatusCode);
 }
 [Fact]public async Task Crash_after_new_company_commit_before_source_mapping_recovers_same_profile(){
  using var f=new SupplierBillFactory(interceptors:[new InterruptMapping()]);var(c,source)=await SetupAsync(f);using var owned=c;
  await Assert.ThrowsAnyAsync<Exception>(()=>CreateAsync(c,source));
  var profiles=await f.ExecuteDbContextAsync(db=>db.TestCompanyProfiles.IgnoreQueryFilters().Select(x=>x.CompanyId).ToListAsync());Assert.Equal(2,profiles.Count);
  var recovered=await CreateAsync(c,source);Assert.Contains(recovered.NewCompanyId!.Value,profiles);
  Assert.Equal(recovered.NewCompanyId,(await CreateAsync(c,source)).NewCompanyId);
  Assert.Equal(2,await f.ExecuteDbContextAsync(db=>db.TestCompanyProfiles.IgnoreQueryFilters().CountAsync()));
 }
 private sealed class InterruptMapping:SaveChangesInterceptor{private int fired;public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData e,InterceptionResult<int> result,CancellationToken ct=default){if(e.Context!.ChangeTracker.Entries<TestCompanyRunRecord>().Any(x=>x.State==EntityState.Added&&x.Entity.Purpose=="fresh_company"&&x.Entity.RecordType=="company")&&Interlocked.Exchange(ref fired,1)==0)throw new OperationCanceledException("Crash after provisioning commit");return ValueTask.FromResult(result);}}
 [Fact]public async Task Failed_population_resumes_in_same_company_without_duplicate_completed_steps(){
  var clock=new SupplierClock();using var f=new SupplierBillFactory(clock:clock);var(c,source)=await SetupAsync(f);using var owned=c;var op=await CreateAsync(c,source);using var target=TargetClient(f,op.NewCompanyId!.Value);
  f.DocumentStorage.FailNext(8);
  for(var i=0;i<12;i++){await f.ExecuteScopeAsync(async sp=>await sp.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>().DispatchPendingAsync(default));clock.Advance();}
  var failed=await GetAsync(c,source,op.Id);Assert.Equal("failed",failed.Status);Assert.Contains(failed.Population!.Steps,x=>x.Status=="completed");
  f.DocumentStorage.FailNext(0);var resume=await c.PostAsJsonAsync(Root(source)+$"/{op.Id}/resume",new{});Assert.True(resume.IsSuccessStatusCode,await resume.Content.ReadAsStringAsync());
  await TestCompanyPopulationTests.DrainAsync(f,target,op.Population!);var done=await GetAsync(c,source,op.Id);Assert.Equal("completed",done.Status);Assert.Equal(op.NewCompanyId,done.NewCompanyId);Assert.Equal(op.Population!.Id,done.Population!.Id);
  await f.SeedAsync(async db=>{Assert.Equal(2,await db.FinanceCounterparties.IgnoreQueryFilters().CountAsync(x=>x.CompanyId==op.NewCompanyId&&x.CounterpartyType=="customer"));var steps=await db.TestCompanyRunSteps.IgnoreQueryFilters().Where(x=>x.CompanyId==op.NewCompanyId&&x.RunId==op.Population.Id).ToListAsync();Assert.Equal(1,steps.Single(x=>x.Key=="finance_setup").Attempts);Assert.Equal(1,steps.Single(x=>x.Key=="product_catalog").RecoveryCount);Assert.True(steps.Single(x=>x.Key=="product_catalog").Attempts>5);});
 }
 [Fact]public async Task Source_access_alone_cannot_read_or_resume_result_and_forged_operations_are_denied(){
  using var f=new SupplierBillFactory();var(c,source)=await SetupAsync(f);using var owned=c;var op=await CreateAsync(c,source);
  await f.SeedAsync(async db=>{var member=await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x=>x.CompanyId==op.NewCompanyId);member.UpdateRole(CompanyMembershipRole.Employee);});
  Assert.Equal(HttpStatusCode.Forbidden,(await c.GetAsync(Root(source)+$"/{op.Id}")).StatusCode);Assert.Equal(HttpStatusCode.Forbidden,(await c.GetAsync(Root(source))).StatusCode);Assert.Equal(HttpStatusCode.Forbidden,(await c.PostAsJsonAsync(Root(source)+$"/{op.Id}/resume",new{})).StatusCode);
  Assert.Equal(HttpStatusCode.BadRequest,(await c.GetAsync(Root(source)+$"/{Guid.NewGuid()}")).StatusCode);
 }
 [Fact]public async Task Shared_receiving_alias_is_blocked_before_normal_scan_ingests_anything(){
  using var f=new SupplierBillFactory();var(c,source)=await SetupAsync(f);using var owned=c;var op=await CreateAsync(c,source);
  var connection=await f.ExecuteDbContextAsync(async db=>{var owner=(await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x=>x.CompanyId==source)).UserId!.Value;var ids=new List<Guid>();foreach(var company in new[]{source,op.NewCompanyId!.Value}){var m=new MailboxConnection(Guid.NewGuid(),company,owner,MailboxProvider.StandardEmail,company==source?"old@example.invalid":"alias@example.invalid",purpose:MailboxPurpose.Finance);m.ConfigureStandardConnection("manual",MailboxAuthenticationType.ApplicationPassword,"shared-login@example.invalid","imap.example.invalid",993,MailboxTlsMode.ImplicitTls,"smtp.example.invalid",465,MailboxTlsMode.ImplicitTls,MailboxCapability.ReadMessages);m.SetStatus(MailboxConnectionStatus.Active);db.MailboxConnections.Add(m);ids.Add(m.Id);}await db.SaveChangesAsync();return(owner,Id:ids[1]);});
  await f.ExecuteScopeAsync(async sp=>{using var tenant=sp.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(op.NewCompanyId!.Value);var exception=await Assert.ThrowsAsync<InvalidOperationException>(()=>sp.ServiceProvider.GetRequiredService<IConnectedMailboxInboxScanOrchestrator>().ExecuteConnectedMailboxScanAsync(new(op.NewCompanyId.Value,connection.owner,connection.Id,MailboxProvider.StandardEmail,MailboxPurpose.Finance),default));Assert.Contains("isolated physical mailbox",exception.Message);});
  Assert.Equal(0,await f.ExecuteDbContextAsync(db=>db.EmailMessageSnapshots.IgnoreQueryFilters().CountAsync(x=>x.CompanyId==op.NewCompanyId)));
 }
}
