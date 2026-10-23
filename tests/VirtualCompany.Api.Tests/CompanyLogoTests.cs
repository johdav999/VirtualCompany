using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared.Contracts.Companies;
namespace VirtualCompany.Api.Tests;
public sealed partial class MarketingVideoProductionTests
{
    private const string LogoA="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAC0lEQVR4nGP4DwQACfsD/fteaysAAAAASUVORK5CYII=";
    private const string LogoB="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGNgcPj/HwADwgI/a1FO7AAAAABJRU5ErkJggg==";
    private string LogoPath => $"api/companies/{company}/logo";
    private async Task<CompanyLogoDto> SaveLogo(HttpClient c,string? data,string checksum="")
    {
        var response=await c.PutAsJsonAsync(LogoPath,new SaveCompanyLogoRequest(data,checksum));
        Assert.True(response.IsSuccessStatusCode,await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CompanyLogoDto>())!;
    }
    [Fact]
    public async Task Company_logo_roundtrips_replaces_removes_and_rejects_stale_updates_without_changing_other_branding()
    {
        await Seed();using var c=Client();
        await factory.ExecuteDbContextAsync(async db=>{var row=await db.Companies.SingleAsync(x=>x.Id==company);row.UpdateBrandingAndSettings(new CompanyBranding{PrimaryColor="#123456",Theme="custom"},row.Settings);await db.SaveChangesAsync();});
        var saved=await SaveLogo(c,LogoA);Assert.Equal(LogoA,(await c.GetFromJsonAsync<CompanyLogoDto>(LogoPath))!.DataUrl);
        Assert.Equal(HttpStatusCode.Conflict,(await c.PutAsJsonAsync(LogoPath,new SaveCompanyLogoRequest(LogoB,""))).StatusCode);
        var next=await SaveLogo(c,LogoB,saved.Checksum);Assert.NotEqual(saved.Checksum,next.Checksum);
        var empty=await SaveLogo(c,null,next.Checksum);Assert.Null(empty.DataUrl);Assert.Equal("",empty.Checksum);
        await factory.ExecuteDbContextAsync(async db=>{var row=await db.Companies.SingleAsync(x=>x.Id==company);Assert.Equal("#123456",row.Branding.PrimaryColor);Assert.Equal("custom",row.Branding.Theme);});
    }
    [Theory]
    [InlineData("https://example.com/logo.png")]
    [InlineData("data:image/svg+xml;base64,PHN2Zz4=")]
    [InlineData("data:image/png;base64,bm90IGEgcG5n")]
    public async Task Company_logo_rejects_external_active_or_invalid_content(string data)
    {
        await Seed();using var c=Client();Assert.Equal(HttpStatusCode.BadRequest,(await c.PutAsJsonAsync(LogoPath,new SaveCompanyLogoRequest(data,""))).StatusCode);
        Assert.Null((await c.GetFromJsonAsync<CompanyLogoDto>(LogoPath))!.DataUrl);
    }
    [Fact]
    public async Task Company_logo_requires_company_access_and_owner_or_admin_write_permission()
    {
        await Seed();using var c=Client();await SaveLogo(c,LogoA);
        using var foreign=Client(other);
        Assert.Equal(HttpStatusCode.BadRequest,(await foreign.GetAsync(LogoPath)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await foreign.PutAsJsonAsync(LogoPath,new SaveCompanyLogoRequest(LogoB,""))).StatusCode);
        await factory.SeedAsync(db=>{
            var user=new User(Guid.NewGuid(),"logo-member@example.com","Member","dev-header","logo-member");db.Users.Add(user);
            db.CompanyMemberships.Add(new(Guid.NewGuid(),company,user.Id,CompanyMembershipRole.Employee,CompanyMembershipStatus.Active));return Task.CompletedTask;});
        using var member=Client();member.DefaultRequestHeaders.Remove("X-Dev-Auth-Subject");member.DefaultRequestHeaders.Remove("X-Dev-Auth-Email");
        member.DefaultRequestHeaders.Add("X-Dev-Auth-Subject","logo-member");member.DefaultRequestHeaders.Add("X-Dev-Auth-Email","logo-member@example.com");
        Assert.Equal(HttpStatusCode.OK,(await member.GetAsync(LogoPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await member.PutAsJsonAsync(LogoPath,new SaveCompanyLogoRequest(null,""))).StatusCode);
    }
    [Fact]
    public async Task Company_logo_is_frozen_into_each_new_template_and_package_without_rewriting_existing_inputs()
    {
        await Seed();using var c=Client();var firstLogo=await SaveLogo(c,LogoA);var first=await Package(c);
        var replacement=await SaveLogo(c,LogoB,firstLogo.Checksum);var next=await Package(c);
        Assert.NotEqual(first.Id,next.Id);Assert.Equal(next.Id,(await Package(c)).Id);
        await factory.ExecuteDbContextAsync(async db=>{
            foreach(var f in first.Formats){var row=await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().SingleAsync(x=>x.Id==f.Video.Id);using var input=JsonDocument.Parse(row.InputJson);Assert.Equal(LogoA,input.RootElement.GetProperty("logoDataUrl").GetString());}
            foreach(var f in next.Formats){var row=await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().SingleAsync(x=>x.Id==f.Video.Id);using var input=JsonDocument.Parse(row.InputJson);Assert.Equal(LogoB,input.RootElement.GetProperty("logoDataUrl").GetString());}
        });
    }
    [Fact]
    public async Task Onboarding_accepts_uploaded_png_and_retains_it_on_resume_and_completion()
    {
        await Seed();using var c=Client();c.DefaultRequestHeaders.Remove("X-Company-Id");
        var response=await c.PostAsJsonAsync("api/onboarding/workspace",new {Name="Logo onboarding",Industry="Professional Services",BusinessType="Agency",Timezone="Europe/Stockholm",Currency="SEK",Language="en-GB",ComplianceRegion="SE",CurrentStep=1,ExplicitNewCompany=true,Branding=new{LogoUrl=LogoA,PrimaryColor="#123456"}});
        Assert.True(response.IsSuccessStatusCode,await response.Content.ReadAsStringAsync());
        using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync());var id=json.RootElement.GetProperty("companyId").GetGuid();
        var resumed=await c.GetFromJsonAsync<JsonElement>($"api/onboarding/progress?companyId={id}");Assert.Equal(LogoA,resumed.GetProperty("branding").GetProperty("logoUrl").GetString());
        var complete=await c.PostAsJsonAsync("api/onboarding/complete",new {CompanyId=id,Name="Logo onboarding",Industry="Professional Services",BusinessType="Agency",Timezone="Europe/Stockholm",Currency="SEK",Language="en-GB",ComplianceRegion="SE"});
        Assert.True(complete.IsSuccessStatusCode,await complete.Content.ReadAsStringAsync());
        await factory.ExecuteDbContextAsync(async db=>Assert.Equal(LogoA,(await db.Companies.SingleAsync(x=>x.Id==id)).Branding.LogoUrl));
    }
}
