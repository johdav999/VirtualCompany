using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;
namespace VirtualCompany.Infrastructure.Companies;

public sealed class TestCompanyFreshService(VirtualCompanyDbContext db, ICurrentUserCompanyService users,
    IServiceScopeFactory scopes, IAuditEventWriter audit, ITestCompanyExecutionBoundary execution, ITestCompanyTemplateRegistry templates) : ITestCompanyFreshService
{
    public const string Kind = "fresh_company";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record Snapshot(CreateFreshTestCompanyRequest Request, string Timezone, string Language, string Region);
    public async Task<FreshTestCompanyOperationDto> CreateAsync(Guid source, CreateFreshTestCompanyRequest request, CancellationToken ct)
    {
        var executionActor = await OwnerAsync(source, ct);
        request = Normalize(request);
        var generation = TestCompanyExecutionContext.Current?.CompanyId == source ? TestCompanyExecutionContext.Current.Generation : await db.TestCompanyProfiles.IgnoreQueryFilters().Where(x => x.CompanyId == source).Select(x => x.ExecutionGeneration).SingleAsync(ct);
        return await execution.ExecuteAsync(new(source, generation, executionActor, "fresh-command:" + request.IdempotencyKey), "generation", ct => CreateAsyncCoreAsync(source, request, ct), ct);
    }

    private async Task<FreshTestCompanyOperationDto> CreateAsyncCoreAsync(Guid source, CreateFreshTestCompanyRequest request, CancellationToken ct)
    {
        var actor = await OwnerAsync(source,ct); var p = Normalize(request); var fingerprint=TestCompanyPopulationTemplateV1.Hash(JsonSerializer.Serialize(p,Json));
        var id = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () => {
            db.ChangeTracker.Clear(); await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct); await LockAsync(source,ct); await RequireOwnerAsync(source,actor,ct);
            var existing=await db.TestCompanyRuns.IgnoreQueryFilters().SingleOrDefaultAsync(x=>x.CompanyId==source&&x.ExecutionGeneration==TestCompanyExecutionContext.Current!.Generation&&x.IdempotencyKey==p.IdempotencyKey,ct);
            if(existing is not null) { if(existing.Kind!=Kind||existing.RequestFingerprint!=fingerprint||existing.ActorUserId!=actor)throw Invalid("Recover the original operation; this request key already describes another request.",true); await tx.CommitAsync(ct);return existing.Id; }
            var company=await db.Companies.IgnoreQueryFilters().SingleAsync(x=>x.Id==source,ct);
            var r=new TestCompanyRun(Guid.NewGuid(),source,Kind,p.TemplateVersion,p.IdempotencyKey,fingerprint,JsonSerializer.Serialize(new Snapshot(p,company.Timezone??"Europe/Stockholm",company.Language??"en",company.ComplianceRegion??"SE"),Json),actor,false,company.Currency??"SEK");
            r.PinDefinition(templates.Resolve(p.TemplateVersion).Identity.DefinitionHash);
            r.Steps.Add(new(source,r.Id,"provision",0));r.Steps.Add(new(source,r.Id,"populate",1));r.BindGeneration(TestCompanyExecutionContext.Current?.CompanyId == r.CompanyId ? TestCompanyExecutionContext.Current.Generation : 0); db.TestCompanyRuns.Add(r);
            await AuditAsync(r,"company.test_fresh_requested","Reserved a fresh-company operation. Existing business data and external history are preserved.",ct);await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return r.Id;
        });
        return await ContinueAsync(source,id,actor,false,ct);
    }
    public async Task<FreshTestCompanyOperationDto> ResumeAsync(Guid source,Guid id,CancellationToken ct) => await ContinueAsync(source,id,await OwnerAsync(source,ct),true,ct);
    private async Task<FreshTestCompanyOperationDto> ContinueAsync(Guid source,Guid id,Guid actor,bool recover,CancellationToken ct)
    {
        var executionActor = await OwnerAsync(source, ct);
        return await execution.ExecuteAsync(new(source, (await LoadAsync(source,id,ct)).ExecutionGeneration, actor, "fresh-resume:" + id), "generation", ct => ContinueAsyncCoreAsync(source,id,actor,recover,ct), ct);
    }

    private async Task<FreshTestCompanyOperationDto> ContinueAsyncCoreAsync(Guid source,Guid id,Guid actor,bool recover,CancellationToken ct)
    {
        db.ChangeTracker.Clear();var r=await LoadAsync(source,id,ct);if(r.ActorUserId!=actor)throw new UnauthorizedAccessException("Only the initiating owner can recover this provisioning operation.");
        await RequireOwnerAsync(source,actor,ct);
        if (templates.Resolve(r.TemplateVersion).Identity.DefinitionHash != r.DefinitionHash) throw Invalid("The pinned template definition differs from its executor.", true);
        var snapshot=Parameters(r);Guid? target=await ResultCompanyAsync(r,ct);
        if(target is not null)await RequireOwnerAsync(target.Value,actor,ct);
        try {
            // New scope deliberately has no source tenant: P01 owns its atomic, authenticated provisioning boundary.
            using(var scope=scopes.CreateScope()) {
                var created=await scope.ServiceProvider.GetRequiredService<ITestCompanyService>().CreateAsync(new(CreationKey(r),snapshot.Request.Name,true,true,
                    Timezone:snapshot.Timezone,Currency:r.Currency,Language:snapshot.Language,ComplianceRegion:snapshot.Region),ct);
                target=created.CompanyId;
            }
            await RequireOwnerAsync(target.Value,actor,ct);
            await CheckpointAsync(source,id,"provision","company",target.Value,ct);
            using(var scope=scopes.CreateScope()) {
                using var tenant=scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(target.Value);
                var service=scope.ServiceProvider.GetRequiredService<ITestCompanyPopulationService>();
                var p=snapshot.Request;
                var selected = scope.ServiceProvider.GetRequiredService<ITestCompanyPopulationExecutorRegistry>().Resolve(p.TemplateVersion);
                // A newly provisioned result always starts at generation zero, independent of its source.
                var population=await selected.ExecuteAsync(new(target.Value, 0, actor, "fresh-populate:"+id.ToString("N")),new("fresh-populate:"+id.ToString("N"),p.Seed,p.Size,p.StartDate,p.EndDate,p.TemplateVersion,false),ct);
                if(recover)population=await service.ResumeAsync(target.Value,population.Id,ct);
                await CheckpointAsync(source,id,"populate","population_run",population.Id,ct);
            }
        } catch(UnauthorizedAccessException) {throw;}
        catch(Exception ex) when(ex is not OperationCanceledException) {
            // A committed P01 profile is also the stable mapping if its source checkpoint response was lost.
            db.ChangeTracker.Clear();r=await LoadAsync(source,id,ct);target=await ResultCompanyAsync(r,ct);
            if(target is not null) {await RequireOwnerAsync(target.Value,actor,ct);await CheckpointAsync(source,id,"provision","company",target.Value,ct);}
            db.ChangeTracker.Clear();r=await LoadAsync(source,id,ct);
            r.Steps.Single(x=>x.Key==(target is null?"provision":"populate")).Wait("owner_recovery",ex is TestCompanyException known?known.Message:"Provisioning or population preparation was interrupted. Inspect its diagnostics and resume this original operation; its reserved creation key is retained.");r.SetStatus("waiting");
            await AuditAsync(r,"company.test_fresh_recovery_required","The original fresh operation requires recovery; no replacement identity was requested.",ct);await db.SaveChangesAsync(ct);
        }
        return await GetAsync(source,id,ct);
    }
    public async Task<FreshTestCompanyOperationDto> GetAsync(Guid source,Guid id,CancellationToken ct) {await OwnerAsync(source,ct);return await MapAsync(await LoadAsync(source,id,ct),ct);}
    public async Task<IReadOnlyList<FreshTestCompanyOperationDto>> ListAsync(Guid source,CancellationToken ct) {
        await OwnerAsync(source,ct);var rows=await Runs(source).Include(x=>x.Steps).ThenInclude(x=>x.Records).OrderByDescending(x=>x.CreatedUtc).Take(30).ToListAsync(ct);var result=new List<FreshTestCompanyOperationDto>();foreach(var r in rows)result.Add(await MapAsync(r,ct));return result;
    }
    private async Task<FreshTestCompanyOperationDto> MapAsync(TestCompanyRun r,CancellationToken ct) {
        var target=await ResultCompanyAsync(r,ct);var actor=(await users.GetCurrentUserAsync(ct))!.Id;
        if(target is null)return new(r.Id,r.CompanyId,Parameters(r).Request,"waiting",r.CreatedUtc,null,null,null,r.Steps.First().FailureMessage??"Creation is reserved. Resume the original operation.") { DefinitionHash = r.DefinitionHash, ExecutionGeneration = r.ExecutionGeneration };
        await RequireOwnerAsync(target.Value,actor,ct); // Source ownership alone never exposes resulting-company state.
        var name=await db.Companies.IgnoreQueryFilters().AsNoTracking().Where(x=>x.Id==target.Value).Select(x=>x.Name).SingleAsync(ct);
        TestCompanyRunDto? population;
        using(var scope=scopes.CreateScope()) {using var tenant=scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(target.Value);var service=scope.ServiceProvider.GetRequiredService<ITestCompanyPopulationService>();var run=r.Steps.Single(x=>x.Key=="populate").Records.SingleOrDefault()?.RecordId;
            population=run.HasValue?await service.GetAsync(target.Value,run.Value,ct):(await service.ListAsync(target.Value,ct)).SingleOrDefault(x=>x.Parameters.IdempotencyKey=="fresh-populate:"+r.Id.ToString("N"));
        }
        return new(r.Id,r.CompanyId,Parameters(r).Request,population?.Status??"waiting",r.CreatedUtc,target,name,population,population is null?r.Steps.Single(x=>x.Key=="populate").FailureMessage??"Company created. Resume the original operation to queue its baseline.":null) { DefinitionHash = r.DefinitionHash, ExecutionGeneration = r.ExecutionGeneration };
    }
    private async Task CheckpointAsync(Guid source,Guid id,string key,string type,Guid result,CancellationToken ct) => await db.Database.CreateExecutionStrategy().ExecuteAsync(async()=>{
        db.ChangeTracker.Clear();await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);await LockAsync(source,ct);var r=await LoadAsync(source,id,ct);await RequireOwnerAsync(source,r.ActorUserId,ct);var s=r.Steps.Single(x=>x.Key==key);
        var existing=s.Records.SingleOrDefault();if(existing is not null&&existing.RecordId!=result)throw Invalid("The retained operation identity differs. Preserve this operation for inspection.",true);
        if(existing is null)s.Records.Add(new(source,id,key,type,result,"fresh_company"));if(key=="provision")s.Complete();else s.Wait("population","Inspect population in the new company's ordinary controls.");r.SetStatus("waiting");
        await AuditAsync(r,"company.test_fresh_"+key+"_mapped","Retained the fresh operation result before dependent work can repeat.",ct);await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
    });
    private async Task<Guid?> ResultCompanyAsync(TestCompanyRun r,CancellationToken ct) {
        var mapped=r.Steps.Single(x=>x.Key=="provision").Records.SingleOrDefault()?.RecordId;
        var created=await db.TestCompanyProfiles.IgnoreQueryFilters().AsNoTracking().Where(x=>x.CreatedByUserId==r.ActorUserId&&x.IdempotencyKey==CreationKey(r)).Select(x=>(Guid?)x.CompanyId).SingleOrDefaultAsync(ct);
        if(mapped.HasValue&&created!=mapped)throw Invalid("The retained provisioning mapping could not be verified.",true);return created;
    }
    private async Task<Guid> OwnerAsync(Guid company,CancellationToken ct) {var user=await users.GetCurrentUserAsync(ct)??throw new UnauthorizedAccessException();await RequireOwnerAsync(company,user.Id,ct);return user.Id;}
    private async Task RequireOwnerAsync(Guid company,Guid actor,CancellationToken ct) {
        if(!await db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking().AnyAsync(x=>x.CompanyId==company&&x.UserId==actor&&x.Role==CompanyMembershipRole.Owner&&x.Status==CompanyMembershipStatus.Active,ct))throw new UnauthorizedAccessException("Active owner access to both source and resulting companies is required.");
        if(!await db.TestCompanyProfiles.IgnoreQueryFilters().AnyAsync(x=>x.CompanyId==company,ct))throw Invalid("A persistent test company is required.");
    }
    private IQueryable<TestCompanyRun> Runs(Guid source)=>db.TestCompanyRuns.IgnoreQueryFilters().Where(x=>x.CompanyId==source&&x.Kind==Kind);
    private async Task<TestCompanyRun> LoadAsync(Guid source,Guid id,CancellationToken ct)=>await Runs(source).Include(x=>x.Steps).ThenInclude(x=>x.Records).SingleOrDefaultAsync(x=>x.Id==id,ct)??throw Invalid("The fresh operation was not found in this source company.");
    private static string CreationKey(TestCompanyRun r)=>"fresh-create:"+r.Id.ToString("N");
    private static Snapshot Parameters(TestCompanyRun r)=>JsonSerializer.Deserialize<Snapshot>(r.ParametersJson,Json)!;
    private Task LockAsync(Guid source,CancellationToken ct)=>!db.Database.IsSqlServer()?Task.CompletedTask:db.Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int;EXEC @r=sys.sp_getapplock @Resource={"fresh-company:"+source.ToString("N")},@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;IF @r<0 THROW 51000,'Fresh operation is busy.',1;",ct);
    private Task AuditAsync(TestCompanyRun r,string action,string text,CancellationToken ct)=>audit.WriteAsync(new(r.CompanyId,"user",r.ActorUserId,action,"company",r.CompanyId.ToString(),action.EndsWith("recovery_required",StringComparison.Ordinal)?"failed":"succeeded",text,["fresh_company"],new Dictionary<string,string?>{["operationId"]=r.Id.ToString(),["templateVersion"]=r.TemplateVersion,["status"]=r.Status,["resultCompanyId"]=r.Steps.Single(x=>x.Key=="provision").Records.SingleOrDefault()?.RecordId.ToString()},r.CorrelationId),ct);
    private CreateFreshTestCompanyRequest Normalize(CreateFreshTestCompanyRequest p) {
        if(!p.ConfirmNewCompany||string.IsNullOrWhiteSpace(p.Name)||p.Name.Trim().Length>200)throw Invalid("Confirm another company and provide a name of 1–200 characters.");
        var baseline=templates.Normalize(new(p.IdempotencyKey,p.Seed,p.Size,p.StartDate,p.EndDate,p.TemplateVersion,false));
        return p with{IdempotencyKey=baseline.IdempotencyKey,Name=p.Name.Trim(),Size=baseline.Size};
    }
    private static TestCompanyException Invalid(string message,bool conflict=false)=>new(conflict?"test_company_fresh_conflict":"test_company_fresh_invalid",message);
}
