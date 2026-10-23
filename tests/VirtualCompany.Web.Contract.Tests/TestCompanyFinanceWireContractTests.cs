using System.Net;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Api.Tests;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Shared.Contracts.Companies;
using VirtualCompany.Shared.Contracts.Finance;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Contract.Tests;

public sealed class TestCompanyFinanceWireContractTests
{
    [Fact]
    public async Task Actual_finance_client_reads_capabilities_configures_simulation_and_preserves_server_refusals()
    {
        using var factory=new TestWebApplicationFactory(new Dictionary<string,string?>{["TestCompanies:CreationEnabled"]="true"});using var http=factory.CreateClient();
        http.DefaultRequestHeaders.Add("X-Dev-Auth-Subject","p10-wire-owner");http.DefaultRequestHeaders.Add("X-Dev-Auth-Email","p10-wire-owner@example.invalid");
        var companies=new TestCompanyApiClient(http,new CompanyApiTransport(http),false);var created=await companies.CreateAsync(new("p10-wire","P10 wire test",true));var company=created.CompanyId;var api=new FinanceApiClient(http);
        Assert.Empty((await api.TestBankAsync(company)).Bindings);
        var accounting=await api.TestAccountingAsync(company);Assert.Null(accounting.Binding);Assert.All(accounting.Providers,x=>Assert.False(x.Available));Assert.Empty(await api.TestAccountingOperationsAsync(company));
        Assert.Empty((await api.CustomerScenarioSetupAsync(company)).Invoices);Assert.Empty(await api.CustomerScenariosAsync(company));
        var account=Guid.NewGuid();await factory.SeedAsync(async db=>{var cash=new FinanceAccount(Guid.NewGuid(),company,"1930","Wire simulated cash","asset","SEK",0,DateTime.UtcNow);db.AddRange(cash,new CompanyBankAccount(account,company,cash.Id,"Wire simulated account","Simulated bank","•••• 1930","SEK"));await db.SaveChangesAsync();});
        var binding=await api.ConfigureTestBankAsync(company,new(account,0,"SEK"));Assert.Equal("simulated",binding.Mode);Assert.True(binding.Available);
        var input=new InsertSimulatedBankInputsRequest(binding.Id,0,[new("p10-wire-key",123.45m,"SEK",DateTime.UtcNow,"Wire reference","Fictional supplier")]);
        var row=Assert.Single(await api.InsertTestBankInputsAsync(company,input));Assert.Equal(row.Id,Assert.Single(await api.InsertTestBankInputsAsync(company,input)).Id);Assert.Equal(row.Id,Assert.Single(await api.TestBankTransactionsAsync(company,binding.Id)).Id);
        await api.RevokeTestBankAsync(company,binding.Id);Assert.True(Assert.Single((await api.TestBankAsync(company)).Bindings).Revoked);
        var revoked=await Assert.ThrowsAsync<FinanceApiException>(()=>api.InsertTestBankInputsAsync(company,input));Assert.Equal(HttpStatusCode.Conflict,revoked.StatusCode);
        var unsupported=await Assert.ThrowsAsync<FinanceApiException>(()=>api.BindTestAccountingAsync(company,new("unsupported",Guid.NewGuid(),0)));Assert.Equal(HttpStatusCode.BadRequest,unsupported.StatusCode);
        using var foreign=factory.CreateClient();foreign.DefaultRequestHeaders.Add("X-Dev-Auth-Subject","p10-wire-foreign");foreign.DefaultRequestHeaders.Add("X-Dev-Auth-Email","p10-wire-foreign@example.invalid");var denied=await Assert.ThrowsAsync<FinanceApiException>(()=>new FinanceApiClient(foreign).CustomerScenarioSetupAsync(company));Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
        await factory.SeedAsync(async db=>Assert.Empty(await db.Set<VirtualCompany.Domain.Entities.SimulatedBankPayment>().IgnoreQueryFilters().Where(x=>x.CompanyId==company).ToListAsync()));
    }
}
