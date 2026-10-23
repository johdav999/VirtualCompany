using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using VirtualCompany.Infrastructure.Sales;
namespace VirtualCompany.Api.Tests;
public sealed class CompanyLogoVideoClientTests
{
    [Fact]
    public async Task Template_client_adds_frozen_logo_after_planning_without_sending_it_to_the_planner()
    {
        var handler=new Fixture();using var http=new HttpClient(handler);
        var client=new VideoProductionClient(http,Options.Create(new MarketingVideoOptions()));
        await client.SubmitAsync("{\"workflow\":\"template\",\"briefInput\":{\"brief\":\"Logo fixture\"},\"logoDataUrl\":\"data:image/png;base64,fixture\"}","fixture-logo",default);
        Assert.Equal(2,handler.Calls);
    }
    private sealed class Fixture:HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Calls++;using var json=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));object result;
            if(request.RequestUri!.AbsolutePath=="/v1/video-plans")
            {Assert.False(json.RootElement.TryGetProperty("logoDataUrl",out _));result=new {specification=new{brand=new{name="Fixture"}}};}
            else
            {Assert.Equal("data:image/png;base64,fixture",json.RootElement.GetProperty("brand").GetProperty("logoDataUrl").GetString());result=new{id=Guid.NewGuid(),state="queued",progress=new{percent=0}};}
            return new(HttpStatusCode.OK){Content=JsonContent.Create(result)};
        }
    }
}
