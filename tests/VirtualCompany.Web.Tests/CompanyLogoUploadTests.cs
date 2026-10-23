using Bunit;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Web.Components;
using VirtualCompany.Web.Localization.Formatting;
using VirtualCompany.Web.Services;
using System.Text.Json.Nodes;
namespace VirtualCompany.Web.Tests;
public sealed class CompanyLogoUploadTests
{
    private const string Logo="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAC0lEQVR4nGP4DwQACfsD/fteaysAAAAASUVORK5CYII=";
    [Fact]
    public void Valid_file_previews_and_removes_while_invalid_selection_preserves_the_previous_logo()
    {
        using var context=new TestContext();context.JSInterop.Mode=JSRuntimeMode.Loose;context.Services.AddLocalization();
        context.Services.AddSingleton<ILocalDateTimeFormatter,LocalDateTimeFormatter>();context.Services.AddSingleton<INumberFormatter,NumberFormatter>();context.Services.AddSingleton<IMoneyFormatter,MoneyFormatter>();
        string? changed="unchanged";
        var cut=context.RenderComponent<CompanyLogoUpload>(p=>p.Add(x=>x.Value,Logo).Add(x=>x.ValueChanged,(string? value)=>changed=value));
        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("<svg/>","logo.svg",contentType:"image/svg+xml"));
        cut.WaitForAssertion(()=>Assert.Contains("Choose a PNG",cut.Markup));Assert.Equal("unchanged",changed);Assert.Equal(Logo,cut.Find("img").GetAttribute("src"));
        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromBinary(Convert.FromBase64String(Logo[22..]),"logo.png",contentType:"image/png"));
        cut.WaitForAssertion(()=>Assert.Equal(Logo,changed));cut.Find("button").Click();cut.WaitForAssertion(()=>Assert.Null(changed));
    }
    [Fact]
    public async Task Onboarding_client_keeps_branding_through_create_save_resume_and_complete()
    {
        var client=new OnboardingApiClient(new HttpClient(),true);
        var branding=new JsonObject{["logoUrl"]=Logo,["primaryColor"]="#123456"};
        var draft=await client.CreateWorkspaceAsync(new SaveOnboardingRequest{Name="Logo fixture",Industry="Services",BusinessType="Agency",Branding=branding});
        Assert.Equal(Logo,draft.Branding?["logoUrl"]?.GetValue<string>());
        var completed=await client.CompleteAsync(new CompleteOnboardingRequest{CompanyId=draft.CompanyId!.Value,Name="Logo fixture",Industry="Services",BusinessType="Agency",Branding=branding});
        var resumed=await client.GetProgressAsync(completed.CompanyId);Assert.Equal(Logo,resumed?.Branding?["logoUrl"]?.GetValue<string>());
    }
}
