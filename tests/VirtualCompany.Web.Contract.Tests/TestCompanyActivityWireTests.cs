using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Web.Contract.Tests;
public sealed class TestCompanyActivityWireTests
{
    [Fact]
    public async Task Typed_activity_clients_preserve_current_preview_versions_and_native_reset_history()
    {
        using var f=new TestWebApplicationFactory(new Dictionary<string,string?>{["TestCompanies:CreationEnabled"]="true"});using var http=f.CreateClient();http.DefaultRequestHeaders.Add("X-Dev-Auth-Subject","p11-wire-owner");http.DefaultRequestHeaders.Add("X-Dev-Auth-Email","p11-wire-owner@example.invalid");
        var api=new TestCompanyApiClient(http,new CompanyApiTransport(http),false);var company=(await api.CreateAsync(new("p11-wire","P11 disposable wire",true))).CompanyId;
        var baseline=await api.PopulateAsync(company,new("baseline",73,"small",new(2026,1,1),new(2026,1,31)));
        for(var i=0;i<12;i++){await f.ExecuteScopeAsync(s=>s.ServiceProvider.GetRequiredService<VirtualCompany.Infrastructure.Companies.ICompanyOutboxProcessor>().DispatchPendingAsync(default));if((await api.RunAsync(company,baseline.Id)).Status=="completed")break;}
        Assert.Equal("completed",(await api.RunAsync(company,baseline.Id)).Status);var preview=await api.ResetPreviewAsync(company);Assert.Null(preview.PreviewId);Assert.True(preview.Supported,string.Join(",",preview.Blockers));Assert.Empty(await api.ResetsAsync(company));
        var setup=await api.InvoiceSetupAsync(company);var input=new TestCompanyCustomerScheduleInput(new("source",setup.Customers.First().Id,1,73,new(2026,10,14),new(2026,11,14),"P11 draft",1,100,"domestic_25","standard","drafts"));
        var identity=(await api.ScheduleCapabilitiesAsync(company)).Single(x=>x.Scenario.Key=="customer_invoice").Scenario;var settings=new TestCompanyScheduleSettings(identity,input,DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1)),new(9,0),1,new(3,5,DateTime.UtcNow,DateTime.UtcNow.AddDays(7)),10);
        var schedule=await api.CreateScheduleAsync(company,new("schedule",settings));Assert.Equal(schedule.Id,(await api.CreateScheduleAsync(company,new("schedule",settings))).Id);Assert.IsType<TestCompanyCustomerScheduleInput>(schedule.Settings.Input);
        schedule=await api.UpdateScheduleAsync(company,schedule.Id,new(schedule.Version,settings with{EveryDays=2}));schedule=await api.StartScheduleAsync(company,schedule.Id,new(schedule.Version));Assert.Equal("active",schedule.State);schedule=await api.PauseScheduleAsync(company,schedule.Id,new(schedule.Version,true));Assert.Equal("paused",schedule.State);
        var stale=await Assert.ThrowsAsync<TestCompanyApiException>(()=>api.StartScheduleAsync(company,schedule.Id,new(schedule.Version-1)));Assert.Equal(HttpStatusCode.Conflict,stale.Status);
        var saved=await api.SaveResetPreviewAsync(company);var unconfirmed=await Assert.ThrowsAsync<TestCompanyApiException>(()=>api.ConfirmResetAsync(company,new(saved.PreviewId!.Value,saved.Fingerprint,false)));Assert.Equal(HttpStatusCode.Conflict,unconfirmed.Status);
        var result=await api.ConfirmResetAsync(company,new(saved.PreviewId!.Value,saved.Fingerprint,true));Assert.Equal("completed",result.State);Assert.Equal(6,result.CompletedStages);Assert.Equal(result.Id,(await api.ConfirmResetAsync(company,new(saved.PreviewId.Value,saved.Fingerprint,true))).Id);Assert.Equal(result.Id,(await api.RecoverResetAsync(company,result.Id)).Id);Assert.Single(await api.ResetsAsync(company));Assert.Equal(result.Id,(await api.ResetAsync(company,result.Id)).Id);
        var retained=await api.ScheduleAsync(company,schedule.Id);Assert.Equal("paused",retained.State);Assert.Equal(result.Id,retained.QuiescedByResetId);Assert.Equal("completed",(await api.RunAsync(company,baseline.Id)).Status);
        using var foreign=f.CreateClient();foreign.DefaultRequestHeaders.Add("X-Dev-Auth-Subject","p11-wire-foreign");foreign.DefaultRequestHeaders.Add("X-Dev-Auth-Email","p11-wire-foreign@example.invalid");var denied=new TestCompanyApiClient(foreign,new CompanyApiTransport(foreign),false);
        Assert.Equal(HttpStatusCode.Forbidden,(await Assert.ThrowsAsync<TestCompanyApiException>(()=>denied.ResetPreviewAsync(company))).Status);Assert.Equal(HttpStatusCode.Forbidden,(await Assert.ThrowsAsync<TestCompanyApiException>(()=>denied.ConfirmResetAsync(company,new(saved.PreviewId.Value,saved.Fingerprint,true)))).Status);Assert.Equal(HttpStatusCode.Forbidden,(await Assert.ThrowsAsync<TestCompanyApiException>(()=>denied.SchedulesAsync(company))).Status);
    }
}
