using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Shared.Contracts.Marketing;
using VirtualCompany.Web.Components.Marketing;
using VirtualCompany.Web.Services;
namespace VirtualCompany.Web.Tests;
public sealed class MarketingVideoPackagePanelTests
{
    [Fact]
    public void Remove_archives_the_package_and_refreshes_the_content_view()
    {
        using var context = new TestContext(); var transport = new Transport();
        context.Services.AddLocalization();
        context.Services.AddSingleton<VirtualCompany.Web.Localization.Formatting.ILocalDateTimeFormatter, VirtualCompany.Web.Localization.Formatting.LocalDateTimeFormatter>();
        context.Services.AddSingleton<VirtualCompany.Web.Localization.Formatting.INumberFormatter, VirtualCompany.Web.Localization.Formatting.NumberFormatter>();
        context.Services.AddSingleton<VirtualCompany.Web.Localization.Formatting.IMoneyFormatter, VirtualCompany.Web.Localization.Formatting.MoneyFormatter>();
        context.Services.AddSingleton(new MarketingApiClient(transport, false));
        transport.Approved = transport.Approved with { State = "cancelling", IsApproved = false };
        var panel = context.RenderComponent<MarketingVideoPackagePanel>(p => p.Add(x => x.CompanyId, transport.Company).Add(x => x.BriefId, transport.Brief).Add(x => x.BriefVersion, 1));
        panel.FindAll("button").Single(x => x.TextContent == "Remove package").Click();
        panel.WaitForAssertion(() => { Assert.True(transport.Archived); Assert.Empty(panel.FindAll(".video-package__item")); });
    }
    [Fact]
    public void Package_exports_only_approved_format_and_keeps_publication_controls_absent()
    {
        using var context = new TestContext(); var transport = new Transport();
        context.Services.AddLocalization();
        context.Services.AddSingleton<VirtualCompany.Web.Localization.Formatting.ILocalDateTimeFormatter, VirtualCompany.Web.Localization.Formatting.LocalDateTimeFormatter>();
        context.Services.AddSingleton<VirtualCompany.Web.Localization.Formatting.INumberFormatter, VirtualCompany.Web.Localization.Formatting.NumberFormatter>();
        context.Services.AddSingleton<VirtualCompany.Web.Localization.Formatting.IMoneyFormatter, VirtualCompany.Web.Localization.Formatting.MoneyFormatter>();
        context.Services.AddSingleton(new MarketingApiClient(transport, false));
        var panel = context.RenderComponent<MarketingVideoPackagePanel>(p => p.Add(x => x.CompanyId, transport.Company).Add(x => x.BriefId, transport.Brief).Add(x => x.BriefVersion, 1));
        Assert.Contains("brief v1", panel.Markup); Assert.DoesNotContain("v@package", panel.Markup);
        Assert.Equal(3, panel.FindAll("video").Count); Assert.DoesNotContain("Publish", panel.Markup);
        panel.FindAll("button").Single(x => x.TextContent == "Export approved formats").Click();
        panel.WaitForAssertion(() => Assert.NotNull(transport.Export));
        Assert.Equal(transport.Approved.Id, Assert.Single(transport.Export!.Videos).VideoId);
        Assert.Equal(transport.Approved.OutputSha256, transport.Export.Videos[0].ExpectedChecksum);
        panel.WaitForAssertion(() => Assert.Single(panel.FindAll("a[href^='/marketing/video-package/']")));
        Assert.Contains("post text", panel.Markup);
    }
    private sealed class Transport : ICompanyApiTransport
    {
        public Guid Company = Guid.NewGuid(), Brief = Guid.NewGuid(), Package = Guid.NewGuid();
        public bool Archived;
        public Uri? BaseAddress => new("http://fixture/"); public ExportMarketingVideoPackageRequest? Export;
        public MarketingVideoDto Approved = new(Guid.NewGuid(), Guid.NewGuid(), 1, null, "Launch", "ready",100,null,null,Guid.NewGuid(),12,"portrait","template",false,"{}",DateTime.UtcNow,DateTime.UtcNow,OutputSha256:new string('a',64),IsApproved:true);
        public async Task<HttpResponseMessage> SendAsync(Guid company, HttpMethod method, string uri, HttpContent? content, CancellationToken ct)
        {
            Assert.Equal(Company, company); object result;
            if (uri.EndsWith("config")) result = new MarketingVideoConfiguration(true,false);
            else if (uri == $"api/marketing/video-packages/{Package:D}/archive" && method == HttpMethod.Post)
            { Archived = true; result = true; }
            else if (method == HttpMethod.Post)
            { Export = await content!.ReadFromJsonAsync<ExportMarketingVideoPackageRequest>(ct); result = new MarketingVideoPackageExportDto(Guid.NewGuid(),new string('b',64),100,DateTime.UtcNow,"{}"); }
            else if (Archived) result = Array.Empty<MarketingVideoPackageDto>();
            else result = new[] {new MarketingVideoPackageDto(Package,Brief,1,"Launch","Suggested post text",DateTime.UtcNow,
                new[] {new MarketingVideoPackageFormat("portrait",Approved),new MarketingVideoPackageFormat("square",Approved with {Id=Guid.NewGuid(),Format="square",IsApproved=false}),new MarketingVideoPackageFormat("landscape",Approved with {Id=Guid.NewGuid(),Format="landscape",IsApproved=false})},
                Export is null ? [] : new[] {new MarketingVideoPackageExportDto(Guid.NewGuid(),new string('b',64),100,DateTime.UtcNow,"{}")} )};
            return new(HttpStatusCode.OK) {Content = JsonContent.Create(result)};
        }
    }
}
