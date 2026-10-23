using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Shared.Contracts.Marketing;
using VirtualCompany.Web.Components.Marketing;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class MarketingVideoPanelTests
{
    [Fact]
    public void A_create_error_remains_visible_after_background_status_refresh()
    {
        using var context = new TestContext();
        var transport = new VideoTransport { RejectCreate = true };
        context.Services.AddLocalization();
        context.Services.AddSingleton<VirtualCompany.Web.Localization.Formatting.ILocalDateTimeFormatter, VirtualCompany.Web.Localization.Formatting.LocalDateTimeFormatter>();
        context.Services.AddSingleton<VirtualCompany.Web.Localization.Formatting.INumberFormatter, VirtualCompany.Web.Localization.Formatting.NumberFormatter>();
        context.Services.AddSingleton<VirtualCompany.Web.Localization.Formatting.IMoneyFormatter, VirtualCompany.Web.Localization.Formatting.MoneyFormatter>();
        context.Services.AddSingleton(new MarketingApiClient(transport, false));
        var panel = context.RenderComponent<MarketingVideoPanel>(p => p.Add(x => x.CompanyId, transport.Company)
            .Add(x => x.BriefId, transport.Brief).Add(x => x.BriefVersion, 1));
        panel.FindAll("button").Single(b => b.TextContent == "Create video").Click();
        panel.WaitForAssertion(() => Assert.NotEmpty(panel.FindAll("[role=alert]")));
        var message = panel.Find("[role=alert]").TextContent;
        panel.WaitForAssertion(() => Assert.True(transport.ListReads >= 2), TimeSpan.FromSeconds(5));
        Assert.Equal(message, panel.Find("[role=alert]").TextContent);
        Assert.False(transport.Created);
    }

    [Theory]
    [InlineData("Create a cinematic 20-second video.\n**Production:** Exactly 20 seconds, 16:9, 4K.", 20, "landscape")]
    [InlineData("A 30 second portrait video.", 30, "portrait")]
    [InlineData("Duration: 6s. Format: 1:1", 6, "square")]
    [InlineData("Create a 12-second portrait video.\nProduction: 20 seconds, landscape.", 20, "landscape")]
    [InlineData("Scene 1 (0–4s). Scene 2 (4–20s).", 12, "portrait")]
    [InlineData("A 45-second video in landscape.", 12, "landscape")]
    [InlineData("A 20-second or 30-second video, portrait or landscape.", 12, "portrait")]
    [InlineData("", 12, "portrait")]
    public void Initial_settings_follow_explicit_supported_brief_instructions(string brief, int duration, string format)
    {
        Assert.Equal((duration, format), MarketingVideoBriefSettings.Read(brief));
    }

    [Fact]
    public void Provider_choices_and_labelled_speech_are_sent_separately_from_captions()
    {
        using var context = new TestContext();
        var transport = new VideoTransport { AiEnabled = true };
        context.Services.AddLocalization();
        context.Services.AddSingleton<VirtualCompany.Web.Localization.Formatting.ILocalDateTimeFormatter, VirtualCompany.Web.Localization.Formatting.LocalDateTimeFormatter>();
        context.Services.AddSingleton<VirtualCompany.Web.Localization.Formatting.INumberFormatter, VirtualCompany.Web.Localization.Formatting.NumberFormatter>();
        context.Services.AddSingleton<VirtualCompany.Web.Localization.Formatting.IMoneyFormatter, VirtualCompany.Web.Localization.Formatting.MoneyFormatter>();
        context.Services.AddSingleton(new MarketingApiClient(transport, false));
        var panel = context.RenderComponent<MarketingVideoPanel>(p => p.Add(x => x.CompanyId, transport.Company)
            .Add(x => x.BriefId, transport.Brief).Add(x => x.BriefVersion, 1)
            .Add(x => x.BriefTitle, "Launch").Add(x => x.BriefPurpose, "Scene: Show a city.\n**Production:** Exactly 20 seconds, 16:9.\n**Voice-over:** \"Hello world.\"\nVisual direction: pan left.\n**Voice-over:** \"Meet our team.\""));
        Assert.Equal("20", panel.FindAll("select")[0].GetAttribute("value"));
        Assert.Equal("landscape", panel.FindAll("select")[1].GetAttribute("value"));
        Assert.Equal("cinetic-ai", panel.FindAll("select")[2].GetAttribute("value"));
        Assert.Equal("openai", panel.FindAll("select")[4].GetAttribute("value"));
        panel.FindAll("select")[3].Change("elevenlabs");
        panel.FindAll("select")[4].Change("openai");
        panel.FindAll("select")[4].Change("elevenlabs");
        panel.WaitForAssertion(() => Assert.Equal("accountVoice", panel.FindAll("select")[5].GetAttribute("value")));
        panel.FindAll("select")[4].Change("openai");
        panel.WaitForAssertion(() => Assert.Equal("coral", panel.FindAll("select")[5].GetAttribute("value")));
        Assert.Equal("Hello world. Meet our team.", panel.FindAll("textarea")[1].GetAttribute("value"));
        panel.FindAll("textarea")[1].Input(string.Join(" ", Enumerable.Repeat("word", 60)));
        Assert.True(panel.FindAll("button").Single(b => b.TextContent == "Create video").HasAttribute("disabled"));
        Assert.Contains("estimated at 28 seconds", panel.Markup);
        Assert.Null(transport.Request);
        panel.FindAll("select")[0].Change("30");
        panel.FindAll("select")[1].Change("square");
        panel.SetParametersAndRender(p => p.Add(x => x.BriefVersion, 1));
        Assert.Equal("30", panel.FindAll("select")[0].GetAttribute("value"));
        Assert.Equal("square", panel.FindAll("select")[1].GetAttribute("value"));
        Assert.False(panel.FindAll("button").Single(b => b.TextContent == "Create video").HasAttribute("disabled"));
        panel.FindAll("textarea")[1].Input("My reviewed spoken words.");
        panel.FindAll("button").Single(b => b.TextContent == "Create video").Click();
        panel.WaitForAssertion(() => Assert.NotNull(transport.Request));
        Assert.Equal("elevenlabs", transport.Request!.MusicProvider);
        Assert.Equal("openai", transport.Request.NarrationProvider);
        Assert.Equal("My reviewed spoken words.", transport.Request.VoiceoverScript);
        Assert.True(transport.Request.Narration);
        Assert.Equal("coral", transport.Request.VoiceId);
        Assert.Equal(30, transport.Request.DurationSeconds);
        Assert.Equal("square", transport.Request.Format);
        Assert.StartsWith("Scene: Show a city.", transport.Request.VideoPrompt);
    }
    [Fact]
    public void Create_and_reload_show_real_status_and_a_company_scoped_preview()
    {
        using var context = new TestContext();
        context.Services.AddLocalization();
        context.Services.AddSingleton<VirtualCompany.Web.Localization.Formatting.ILocalDateTimeFormatter, VirtualCompany.Web.Localization.Formatting.LocalDateTimeFormatter>();
        context.Services.AddSingleton<VirtualCompany.Web.Localization.Formatting.INumberFormatter, VirtualCompany.Web.Localization.Formatting.NumberFormatter>();
        context.Services.AddSingleton<VirtualCompany.Web.Localization.Formatting.IMoneyFormatter, VirtualCompany.Web.Localization.Formatting.MoneyFormatter>();
        var transport = new VideoTransport();
        context.Services.AddSingleton(new MarketingApiClient(transport, false));
        var panel = context.RenderComponent<MarketingVideoPanel>(p => p.Add(x => x.CompanyId, transport.Company)
            .Add(x => x.BriefId, transport.Brief).Add(x => x.BriefVersion, 1));
        panel.FindAll("button").Single(b => b.TextContent == "Create video").Click();
        panel.WaitForAssertion(() => Assert.Contains("Queued", panel.Markup));
        transport.Ready = true;
        panel.Dispose();
        var reloaded = context.RenderComponent<MarketingVideoPanel>(p => p.Add(x => x.CompanyId, transport.Company)
            .Add(x => x.BriefId, transport.Brief).Add(x => x.BriefVersion, 1));
        Assert.Equal($"/marketing/video-preview/{transport.Company:D}/{transport.Job:D}", reloaded.Find("video").GetAttribute("src"));
        Assert.Contains("human review required", reloaded.Markup, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("QA findings", reloaded.Markup);
        reloaded.FindAll("button").Single(b => b.TextContent == "Delete version").Click();
        Assert.False(transport.Deleted);
        reloaded.FindAll("button").Single(b => b.TextContent == "Keep version").Click();
        Assert.False(transport.Deleted);
        reloaded.FindAll("button").Single(b => b.TextContent == "Delete version").Click();
        reloaded.FindAll("button").Single(b => b.TextContent == "Confirm delete").Click();
        reloaded.WaitForAssertion(() => Assert.True(transport.Deleted));
        reloaded.WaitForAssertion(() => Assert.Empty(reloaded.FindAll("video")));
    }
    private sealed class VideoTransport : ICompanyApiTransport
    {
        public Guid Company = Guid.NewGuid(), Brief = Guid.NewGuid(), Job = Guid.NewGuid();
        public bool Created, Ready, Deleted;
        public bool AiEnabled;
        public bool RejectCreate;
        public int ListReads;
        public CreateMarketingVideoRequest? Request;
        public Uri? BaseAddress => new("http://fixture/");
        public async Task<HttpResponseMessage> SendAsync(Guid companyId, HttpMethod method, string uri, HttpContent? content, CancellationToken ct)
        {
            Assert.Equal(Company, companyId);
            if (RejectCreate && method == HttpMethod.Post)
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { title = "This brief requires native 4K footage. No paid render was started." }) };
            if (method == HttpMethod.Delete) { Deleted = true; Created = false; return new HttpResponseMessage(HttpStatusCode.NoContent); }
            object result;
            if (uri.Contains("video-production/voices")) result = new[] { new MarketingNarrationVoice(uri.Contains("elevenlabs") ? "accountVoice" : "coral", "Test voice") };
            else if (uri.EndsWith("config")) result = new MarketingVideoConfiguration(true, AiEnabled);
            else
            {
                if (method == HttpMethod.Get) ListReads++;
                if (method == HttpMethod.Post) { Created = true; Request = await content!.ReadFromJsonAsync<CreateMarketingVideoRequest>(cancellationToken: ct); }
                var dto = new MarketingVideoDto(Job, Brief, 1, null, "Prosa launch", Ready ? "ready" : "queued", Ready ? 100 : 0,
                    null, null, Ready ? Job : null, 12, "portrait", "template", false, "{\"shipReady\":false}", DateTime.UtcNow, DateTime.UtcNow);
                result = method == HttpMethod.Post ? dto : Created ? new[] { dto } : Array.Empty<MarketingVideoDto>();
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result) };
        }
    }
}

