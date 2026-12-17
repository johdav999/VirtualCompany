using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Shared.Contracts.Marketing;
using VirtualCompany.Web.Components.Marketing;
using VirtualCompany.Web.Localization.Formatting;
using VirtualCompany.Web.Pages.Marketing;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class MarketingAcquisitionPanelTests
{
    [Fact]
    public void Results_show_recorded_counts_and_keep_configuration_off_the_page()
    {
        var client = new Transport();
        using var context = Context(client);
        var panel = context.RenderComponent<MarketingAcquisitionPanel>(p => p.Add(c => c.CompanyId,client.Company)
            .Add(c => c.CampaignId,client.Campaign).Add(c => c.ResultsOnly,true));
        panel.WaitForAssertion(() => Assert.Equal(new[] { "6","3","2","1" },panel.FindAll("dd").Select(x => x.TextContent)));
        Assert.Empty(panel.FindAll("select,textarea,input"));
        Assert.Contains(client.Campaign.ToString(),panel.Find("a").GetAttribute("href"));
        Assert.Equal(0,client.Requests);
    }

    [Fact]
    public void Public_offer_renders_reviewed_copy_and_consent_is_optional()
    {
        using var context = Context(new Transport());
        var fixture = new PublicOfferTransport();
        context.Services.AddSingleton(new HttpClient(fixture) { BaseAddress = new Uri("https://fixture/") });
        var form = context.RenderComponent<PublicCampaignInquiry>(p => p.Add(c => c.Token,"approved-fixture"));
        form.WaitForAssertion(() => Assert.Equal("Book a renewal consultation",form.Find("h1").TextContent));
        Assert.Equal("Send inquiry",form.Find("button[type=submit]").TextContent);
        Assert.False(form.Find("input[type=checkbox]").HasAttribute("checked"));
        Assert.False(form.Find("input[type=checkbox]").HasAttribute("required"));
        Capture("offer",form.Markup);
        form.Find("input[autocomplete=name]").Change("Test customer");
        form.Find("input[type=email]").Change("test@example.invalid");
        form.Find("form").Submit();
        form.WaitForAssertion(() => Assert.False(fixture.Captured!.FollowUpConsent));
        Assert.Empty(form.FindAll("form"));
        Assert.Equal("Your inquiry has been received.",form.Find("h1").TextContent);
    }

    [Fact]
    public void Welcome_editor_exposes_timing_copy_and_draft_actions()
    {
        var client = new Transport();
        using var context = Context(client);
        var panel = context.RenderComponent<MarketingAcquisitionPanel>(p => p.Add(c => c.CompanyId,client.Company)
            .Add(c => c.CampaignId,client.Campaign).Add(c => c.ExpandSetup,true));
        panel.WaitForAssertion(() => Assert.Single(panel.FindAll(".acq-columns section:last-child button.btn-outline-primary")));
        panel.Find(".acq-columns section:last-child button.btn-outline-primary").Click();
        Assert.Equal("Thank you for your inquiry",panel.Find("input[maxlength='300']").GetAttribute("value"));
        Assert.Single(panel.FindAll("textarea"));
        Capture("welcome-editor",panel.Markup);
    }

    private static void Capture(string name,string markup)
    {
        var folder = Environment.GetEnvironmentVariable("MARKETING_ACQUISITION_UAT_OUTPUT");
        if (string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,name + ".html"),markup);
    }

    private sealed class PublicOfferTransport : HttpMessageHandler
    {
        public CampaignInquiry? Captured { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.Equal("/api/public/campaign-offers/approved-fixture",request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Get) return new(HttpStatusCode.OK) { Content = JsonContent.Create(new PublicCampaignOffer(
                "Meet with our customer team for a 20-minute review of your current plan and renewal options. Tell us what matters to your business and we’ll help you plan the next step.",
                "Book a renewal consultation",true)) };
            Captured = await request.Content!.ReadFromJsonAsync<CampaignInquiry>(ct);
            return new(HttpStatusCode.Accepted);
        }
    }

    [Fact]
    public void Exact_offer_preview_opens_work_review_before_a_public_link_is_available()
    {
        var client = new Transport();
        using var context = Context(client);
        var panel = context.RenderComponent<MarketingAcquisitionPanel>(p => p.Add(c => c.CompanyId,client.Company)
            .Add(c => c.CampaignId,client.Campaign).Add(c => c.ExpandSetup,true));
        panel.WaitForAssertion(() => Assert.Contains("A 20-minute review of your current plan and renewal options.",panel.Markup));
        Assert.Contains("Renewal consultation · v1",panel.Find("select").TextContent);
        panel.Find(".acq-columns section:first-child button").Click();
        panel.WaitForAssertion(() => Assert.Single(panel.FindAll($"a[href*='{client.Review}']")));
        Assert.Empty(panel.FindAll("a[href*='/offer/']"));
        panel.Find(".acq-columns section:first-child button").Click();
        panel.WaitForAssertion(() => Assert.Single(panel.FindAll("a[href$='/offer/signed-token']")));
    }

    private static TestContext Context(Transport transport)
    {
        var context = new TestContext();
        context.Services.AddLocalization();
        context.Services.AddSingleton<ILocalDateTimeFormatter,LocalDateTimeFormatter>();
        context.Services.AddSingleton<INumberFormatter,NumberFormatter>();
        context.Services.AddSingleton<IMoneyFormatter,MoneyFormatter>();
        context.Services.AddSingleton(new MarketingApiClient(transport,false));
        return context;
    }

    private sealed class Transport : ICompanyApiTransport
    {
        public Guid Company { get; } = Guid.NewGuid();
        public Guid Campaign { get; } = Guid.NewGuid();
        public Guid Review { get; } = Guid.NewGuid();
        public int Requests { get; private set; }
        public Uri? BaseAddress => new("https://fixture/");
        public Task<HttpResponseMessage> SendAsync(Guid company,HttpMethod method,string uri,HttpContent? content,CancellationToken ct)
        {
            Assert.Equal(Company,company);
            Assert.Contains(Campaign.ToString(),uri);
            object result;
            if (method == HttpMethod.Get)
                result = new CampaignAcquisitionReport("Renewal consultations",true,[new(Guid.NewGuid(),"Renewal consultation",1,
                    "A 20-minute review of your current plan and renewal options.","Book a renewal consultation",3)],
                    [new(1,0,"Thank you for your inquiry","Thanks for your interest. A member of our customer team will be in touch to arrange a renewal consultation.",3,2)],
                    6,3,2,1,1,"revision",true,0,0,0,1,[],true,true,true);
            else
                result = ++Requests == 1 ? new CampaignOfferLink(null,Review,"pending") : new CampaignOfferLink("signed-token",Review,"approved");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result) });
        }
    }
}
