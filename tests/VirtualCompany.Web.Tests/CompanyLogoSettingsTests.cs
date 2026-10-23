using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Shared.Contracts.Companies;
using VirtualCompany.Web.Localization.Formatting;
using VirtualCompany.Web.Pages;
using VirtualCompany.Web.Services;
namespace VirtualCompany.Web.Tests;
public sealed class CompanyLogoSettingsTests
{
    [Fact]
    public void Saved_logo_is_bound_to_the_real_preview_and_removal_is_saved_explicitly()
    {
        using var context=new TestContext();context.Services.AddLocalization();context.JSInterop.Mode=JSRuntimeMode.Loose;
        context.Services.AddSingleton<ILocalDateTimeFormatter,LocalDateTimeFormatter>();context.Services.AddSingleton<INumberFormatter,NumberFormatter>();context.Services.AddSingleton<IMoneyFormatter,MoneyFormatter>();
        var transport=new LogoTransport();
        using var http=new HttpClient(new Auth(transport.Company)){BaseAddress=new("http://fixture/")};
        context.Services.AddSingleton(new OnboardingApiClient(http));context.Services.AddSingleton(new CompanyLogoApiClient(transport));
        context.Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().NavigateTo($"/settings/company-logo?companyId={transport.Company}");
        var cut=context.RenderComponent<CompanyLogoSettings>();
        cut.WaitForAssertion(()=>Assert.Equal(transport.Image,cut.Find("img").GetAttribute("src")));
        var remove=cut.FindAll("button").Single(x=>x.TextContent=="Remove logo");remove.Click();
        Assert.Empty(cut.FindAll("img"));Assert.Null(transport.Saved);
        cut.FindAll("button").Single(x=>x.TextContent=="Save logo").Click();
        cut.WaitForAssertion(()=>Assert.NotNull(transport.Saved));Assert.Null(transport.Saved!.DataUrl);Assert.Equal("version-one",transport.Saved.ExpectedChecksum);
        Assert.Contains("Company logo removed.",cut.Markup);
    }
    private sealed class LogoTransport:ICompanyApiTransport
    {
        public Guid Company=Guid.NewGuid();public string Image="data:image/png;base64,fixture";public SaveCompanyLogoRequest? Saved;
        public Uri? BaseAddress=>new("http://fixture/");
        public async Task<HttpResponseMessage> SendAsync(Guid company,HttpMethod method,string uri,HttpContent? content,CancellationToken ct)
        {
            Assert.Equal(Company,company);
            if(method==HttpMethod.Put) Saved=await content!.ReadFromJsonAsync<SaveCompanyLogoRequest>(ct);
            return new(HttpStatusCode.OK){Content=JsonContent.Create(new CompanyLogoDto(Saved is null?Image:Saved.DataUrl,Saved is null?"version-one":""))};
        }
    }
    private sealed class Auth(Guid company):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {Content=JsonContent.Create(new{user=new{id=Guid.NewGuid(),email="fixture@example.com",displayName="Owner",authProvider="fixture",authSubject="owner"},memberships=new[]{new{companyId=company,membershipRole="owner",status="active",companyName="Fixture"}},activeCompany=new{companyId=company,membershipRole="owner",status="active",companyName="Fixture"},companySelectionRequired=false})});
    }
}
