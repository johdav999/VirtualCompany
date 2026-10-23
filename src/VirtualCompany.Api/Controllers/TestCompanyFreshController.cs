using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Companies;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Companies;
namespace VirtualCompany.Api.Controllers;
[ApiController,Route("api/test-companies/{companyId:guid}/fresh-companies")]
[Authorize(Policy=CompanyPolicies.CompanyMember),RequireCompanyContext]
public sealed class TestCompanyFreshController(ITestCompanyFreshService service):ControllerBase
{
    [HttpPost]public Task<ActionResult<FreshTestCompanyOperationDto>> Create(Guid companyId,CreateFreshTestCompanyRequest request,CancellationToken ct)=>Call(()=>service.CreateAsync(companyId,request,ct),true);
    [HttpGet]public Task<ActionResult<IReadOnlyList<FreshTestCompanyOperationDto>>> List(Guid companyId,CancellationToken ct)=>Call(()=>service.ListAsync(companyId,ct));
    [HttpGet("{operationId:guid}")]public Task<ActionResult<FreshTestCompanyOperationDto>> Get(Guid companyId,Guid operationId,CancellationToken ct)=>Call(()=>service.GetAsync(companyId,operationId,ct));
    [HttpPost("{operationId:guid}/resume")]public Task<ActionResult<FreshTestCompanyOperationDto>> Resume(Guid companyId,Guid operationId,CancellationToken ct)=>Call(()=>service.ResumeAsync(companyId,operationId,ct),true);
    private async Task<ActionResult<T>> Call<T>(Func<Task<T>> action,bool accepted=false){try{var result=await action();return accepted?Accepted(result):result;}catch(UnauthorizedAccessException){return Forbid();}catch(TestCompanyException ex){return Problem(statusCode:ex.Code.EndsWith("conflict",StringComparison.Ordinal)?409:400,title:"Fresh company could not proceed",detail:ex.Message,extensions:new Dictionary<string,object?>{["code"]=ex.Code});}}
}
