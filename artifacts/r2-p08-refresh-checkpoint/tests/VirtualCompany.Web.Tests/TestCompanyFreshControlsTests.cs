using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Shared.Contracts.Companies;
using VirtualCompany.Web.Pages;
using VirtualCompany.Web.Services;
namespace VirtualCompany.Web.Tests;
public sealed class TestCompanyFreshControlsTests
{
 [Fact]public void Uncertain_request_reuses_original_snapshot_and_does_not_implicitly_switch_company(){
  using var context=new TestContext().AddVirtualCompanyWebPresentationServices();context.JSInterop.Mode=JSRuntimeMode.Loose;context.JSInterop.SetupModule("./js/test-company-controls.js").Mode=JSRuntimeMode.Loose;
  var h=new Handler();using var http=new HttpClient(h){BaseAddress=new("https://example.test")};context.Services.AddSingleton(new TestCompanyApiClient(http,new CompanyApiTransport(http),false));context.Services.AddSingleton(new OnboardingApiClient(http));
  var company=Guid.NewGuid();var cut=context.RenderComponent<TestCompanyFreshControls>(p=>p.Add(x=>x.CompanyId,company).Add(x=>x.UserId,Guid.NewGuid()));cut.WaitForElement("#fresh-name");cut.WaitForAssertion(()=>Assert.False(cut.Find("fieldset").HasAttribute("disabled")));
  cut.Find("#fresh-name").Change("Fresh demo");cut.Find("#fresh-confirm").Change(true);cut.Find("form").Submit();cut.WaitForAssertion(()=>Assert.Contains("Retry the same request",cut.Markup,StringComparison.OrdinalIgnoreCase));Assert.True(cut.Find("fieldset").HasAttribute("disabled"));cut.Find("form").Submit();cut.WaitForAssertion(()=>Assert.Equal(2,h.Bodies.Count));Assert.Equal(h.Bodies[0],h.Bodies[1]);cut.WaitForElement(".fresh-operation");Assert.Contains("Select and inspect new company",cut.Markup);Assert.Contains("credentials",cut.Markup,StringComparison.OrdinalIgnoreCase);Assert.Contains("companyId=",cut.Find(".fresh-actions a").GetAttribute("href"));Assert.All(h.Companies,x=>Assert.Equal(company.ToString(),x));
 }
 private sealed class Handler:HttpMessageHandler{public List<string>Bodies=[];public List<string>Companies=[];private FreshTestCompanyOperationDto? op;protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct){Companies.Add(r.Headers.GetValues("X-Company-Id").Single());object body;if(r.Method==HttpMethod.Post){var json=await r.Content!.ReadAsStringAsync(ct);Bodies.Add(json);if(Bodies.Count==1)throw new HttpRequestException("Lost response");var p=JsonSerializer.Deserialize<CreateFreshTestCompanyRequest>(json,new JsonSerializerOptions(JsonSerializerDefaults.Web))!;op=new(Guid.NewGuid(),Guid.Parse(Companies.Last()),p,"waiting",DateTime.UtcNow,Guid.NewGuid(),p.Name,null,"Company created; original population requires recovery");body=op;}else if(r.RequestUri!.AbsolutePath.EndsWith("templates"))body=TestCompanyScenarioFixtures.Templates;else body=op is null?Array.Empty<FreshTestCompanyOperationDto>():new[]{op};return new(HttpStatusCode.OK){Content=JsonContent.Create(body)};}}
}
