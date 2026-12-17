using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Shared.Contracts.Marketing;
using VirtualCompany.Web.Components.Marketing;
using VirtualCompany.Web.Localization.Formatting;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class MarketingMultitrackTests
{
    [Fact]
    public void Suggested_cut_maps_trimmed_segments_and_parallel_audio_across_two_ranges()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), m = Guid.NewGuid();
        var manifest = new CaptureManifest(Guid.NewGuid(),20_000_000,[
            new("video","gameplay",[new(a,"a",0,200_000,10_000_000),new(b,"b",10_000_000,500_000,10_000_000)]),
            new("audio","microphone",[new(m,"m",5_000_000,100_000,10_000_000)])]);
        var rows = MultitrackEdit.FromManifest(manifest,[new(9000,12000,"First"),new(16000,18000,"Next")],(t,s)=>t.Role);
        Assert.Equal(4,rows.Count);
        Assert.Equal((9.2m,0m,1m),(rows[0].SourceSeconds,rows[0].PositionSeconds,rows[0].DurationSeconds));
        Assert.Equal((0.5m,1m,2m),(rows[1].SourceSeconds,rows[1].PositionSeconds,rows[1].DurationSeconds));
        Assert.Equal((4.1m,0m,3m),(rows[2].SourceSeconds,rows[2].PositionSeconds,rows[2].DurationSeconds));
        Assert.Equal((6.5m,3m,2m),(rows[3].SourceSeconds,rows[3].PositionSeconds,rows[3].DurationSeconds));
        rows[2].GainDb=-18;
        Assert.Equal(-18d,rows[2].Clip().GainDb);
        Assert.Null(rows[0].Clip().GainDb);
        rows[0].ToggleInset(1920,1080);
        Assert.True(rows[0].FitsCanvas(1920,1080));
        Assert.Equal(new CaptureRectangle(1280,720,640,360),rows[0].Clip().Rect);
        Assert.False(rows[0].FitsCanvas(1080,1920));
    }

    [Fact]
    public void Read_only_panel_shows_approved_sources_and_media_without_modifying_anything()
    {
        var transport = new Transport();
        using var context = Context(transport);
        var panel = Render(context,transport,false);
        panel.WaitForAssertion(()=>Assert.Contains("Fixture window", panel.Markup));
        Assert.True(panel.Find("button.capture-render").HasAttribute("disabled"));
        Assert.Empty(panel.FindAll("input[type=file], details"));
        Assert.True(panel.Find(".capture-source input").HasAttribute("disabled"));
        Assert.Empty(transport.Writes);
    }

    [Fact]
    public void Earlier_media_is_appended_without_repeating_the_cursor_or_losing_edits()
    {
        var transport = new Transport { Paged=true };
        using var context = Context(transport);
        var panel = Render(context,transport,true);
        panel.WaitForAssertion(()=>Assert.Single(panel.FindAll("tbody .btn-outline-primary")));
        panel.Find("tbody .btn-outline-primary").Click();
        panel.Find("input[aria-label='Gain (dB)']").Change("-7");
        panel.FindAll("button").Single(b=>b.TextContent=="Load earlier media").Click();
        panel.WaitForAssertion(()=>Assert.Equal(2,panel.FindAll(".capture-grid tbody tr").Count));
        Assert.Contains("Older music.wav",panel.Markup);
        Assert.DoesNotContain("Load earlier media",panel.Markup);
        Assert.Equal("-7",panel.Find("input[aria-label='Gain (dB)']").GetAttribute("value"));
    }

    [Fact]
    public void Render_uses_the_edited_timeline_and_retries_the_same_bytes_with_the_same_key()
    {
        var transport = new Transport { FailFirstRender=true };
        using var context = Context(transport);
        var panel = Render(context,transport,true);
        panel.WaitForAssertion(()=>Assert.Single(panel.FindAll("tbody .btn-outline-primary")));
        panel.Find("tbody .btn-outline-primary").Click();
        panel.Find("input[aria-label='Gain (dB)']").Change("-15");
        panel.Find("button.capture-render").Click();
        panel.WaitForAssertion(()=>Assert.Single(transport.Writes));
        panel.Find("button.capture-render").Click();
        panel.WaitForAssertion(()=>Assert.Equal(2,transport.Writes.Count));
        Assert.Equal(transport.Writes[0],transport.Writes[1]);
        Assert.Equal(-15d,transport.LastTimeline!.Clips.Single().GainDb);
        panel.Find("input[aria-label='Gain (dB)']").Change("-10");
        panel.Find("button.capture-render").Click();
        panel.WaitForAssertion(()=>Assert.Equal(3,transport.Writes.Count));
        Assert.NotEqual(transport.Writes[0],transport.Writes[2]);
        for (var i=0; i<3; i++)
        {
            panel.FindAll("button").Single(button=>button.TextContent=="Retry this render").Click();
            panel.WaitForAssertion(()=>Assert.Equal(i+1,transport.Retries.Count));
        }
        Assert.Equal(transport.Retries[0],transport.Retries[1]);
        Assert.NotEqual(transport.Retries[1],transport.Retries[2]);
    }

    [Fact]
    public void Capture_and_render_poll_to_completion_and_a_manager_reviews_the_checksum()
    {
        var transport = new Transport { LiveFlow=true };
        using var context = Context(transport);
        var panel = Render(context,transport,true);
        panel.WaitForAssertion(()=>Assert.Single(panel.FindAll(".capture-source")));
        panel.Find(".capture-source input").Change(true);
        panel.FindAll(".capture-grid .capture-settings select")[0].Change("720");
        panel.FindAll(".capture-grid .capture-settings select")[1].Change("50");
        panel.Find(".capture-grid .btn-primary").Click();
        panel.WaitForAssertion(()=>Assert.Contains("Recording session · Recording",panel.Markup),TimeSpan.FromSeconds(6));
        panel.FindAll("button").Single(b=>b.TextContent=="Stop").Click();
        panel.WaitForAssertion(()=>Assert.Equal(2,panel.FindAll(".capture-editor tbody tr").Count),TimeSpan.FromSeconds(6));
        Assert.False(panel.Find(".capture-grid .btn-primary").HasAttribute("disabled"));
        panel.FindAll(".capture-track-controls input")[1].Change("1.5");
        panel.WaitForAssertion(()=>Assert.Equal("1.5",((AngleSharp.Html.Dom.IHtmlInputElement)panel.Find(".capture-editor input[aria-label='Position (s)']")).Value));
        panel.FindAll(".capture-track-controls input")[2].Change("-6");
        panel.WaitForAssertion(()=>Assert.All(panel.FindAll(".capture-editor input[aria-label='Gain (dB)']"), e=>Assert.Equal("-6",((AngleSharp.Html.Dom.IHtmlInputElement)e).Value)));
        panel.Find("button.capture-render").Click();
        panel.WaitForAssertion(()=>Assert.Single(panel.FindAll("video[controls]")),TimeSpan.FromSeconds(6));
        Assert.All(transport.LastTimeline!.Clips,c=>Assert.Equal(-6d,c.GainDb));
        Assert.Equal(new[]{1_500_000L,7_500_000L},transport.LastTimeline.Clips.Select(c=>c.TimelineStartUs));
        Assert.Contains(transport.Job.ToString("D"),panel.Find("video").GetAttribute("src"));
        var approve = panel.FindAll("button").Single(b=>b.TextContent=="Approve this version");
        Assert.True(approve.HasAttribute("disabled"));
        panel.Find(".capture-critique textarea").Change("Show the craft entering the station.");
        panel.Find(".capture-critique input[type=text]").Change("Wishlist on Steam");
        Assert.True(panel.Find(".capture-critique button").HasAttribute("disabled"));
        Assert.Equal(0,transport.Critiques);
        panel.Find(".capture-critique input[type=checkbox]").Change(true);
        panel.Find(".capture-critique button").Click();
        panel.WaitForAssertion(()=>Assert.Contains("The craft is visible",panel.Markup));
        Assert.False(transport.Reviewed);
        panel.Find("input[aria-label='I reviewed the picture and sound of this version.']").Change(true);
        panel.FindAll("button").Single(b=>b.TextContent=="Approve this version").Click();
        panel.WaitForAssertion(()=>Assert.Contains("Version approved",panel.Markup));
        Assert.True(transport.Reviewed);
    }

    [Fact]
    public void Agent_uses_decoded_evidence_and_only_adds_paid_audio_after_user_consent()
    {
        var transport = new Transport { Production=true };
        using var context = Context(transport);
        var panel = Render(context,transport,true);
        panel.WaitForAssertion(()=>Assert.Contains("Load session into timeline",panel.Markup));
        panel.FindAll("textarea")[0].Change("Create a trailer for our space game.");
        panel.Find("details.capture-card select").Change("en");
        panel.FindAll("button").Single(b=>b.TextContent=="Plan shots").Click();
        panel.WaitForAssertion(()=>Assert.Contains("Show docking",panel.Markup));
        panel.FindAll("button").Single(b=>b.TextContent=="Analyze frames and suggest a cut").Click();
        panel.WaitForAssertion(()=>Assert.Contains("Show the landing",panel.Markup));
        Assert.Contains("Dropped frames 13 · Events 1",panel.Find(".capture-quality summary").TextContent);
        Assert.Contains("optional source",panel.Find(".capture-quality ol").TextContent);
        Assert.Contains("Source unavailable",panel.Find(".capture-quality ol").TextContent);
        panel.FindAll("button").Single(b=>b.TextContent=="Replace timeline with suggested cut").Click();
        Assert.Single(panel.FindAll(".capture-editor tbody tr"));
        var fieldset=panel.Find("details.capture-card fieldset");
        Assert.True(fieldset.QuerySelectorAll("button").Single(b=>b.TextContent=="Generate and add voiceover").HasAttribute("disabled"));
        Assert.Equal(0,transport.Narrations);
        panel.FindAll("details.capture-card input[type=checkbox]")[0].Change(true);
        panel.FindAll("button").Single(b=>b.TextContent=="Generate and add voiceover").Click();
        panel.WaitForAssertion(()=>Assert.Equal(2,panel.FindAll(".capture-editor tbody tr").Count));
        Assert.Equal(1,transport.Narrations);
        panel.FindAll("details.capture-card textarea")[2].Change("Gently rising strings");
        Assert.True(panel.FindAll("button").Single(b=>b.TextContent=="Generate and add music").HasAttribute("disabled"));
        panel.FindAll("details.capture-card input[type=checkbox]")[1].Change(true);
        panel.FindAll("button").Single(b=>b.TextContent=="Generate and add music").Click();
        panel.WaitForAssertion(()=>Assert.Equal(3,panel.FindAll(".capture-editor tbody tr").Count));
        Assert.Equal("-18",panel.FindAll("input[aria-label='Gain (dB)']").Last().GetAttribute("value"));
    }

    private static IRenderedComponent<MarketingMultitrack> Render(TestContext context, Transport transport, bool manage) =>
        context.RenderComponent<MarketingMultitrack>(p=>p.Add(c=>c.CompanyId,transport.Company)
            .Add(c=>c.AgentId,transport.Agent).Add(c=>c.UserId,Guid.NewGuid()).Add(c=>c.CanManage,manage));

    private static TestContext Context(Transport transport)
    {
        var context = new TestContext();
        context.JSInterop.Mode=JSRuntimeMode.Loose;
        context.Services.AddLocalization();
        context.Services.AddSingleton<ILocalDateTimeFormatter,LocalDateTimeFormatter>();
        context.Services.AddSingleton<INumberFormatter,NumberFormatter>();
        context.Services.AddSingleton<IMoneyFormatter,MoneyFormatter>();
        context.Services.AddSingleton(new MarketingApiClient(transport,false));
        return context;
    }

    private sealed class Transport : ICompanyApiTransport
    {
        public Guid Company { get; }=Guid.NewGuid();
        public Guid Agent { get; }=Guid.NewGuid();
        private readonly Guid asset=Guid.NewGuid();
        private readonly Guid session=Guid.NewGuid();
        public Guid Job { get; }=Guid.NewGuid();
        private bool stopping;
        public bool Reviewed { get; private set; }
        public int Critiques { get; private set; }
        public bool LiveFlow { get; init; }
        public bool Production { get; init; }
        public bool Paged { get; init; }
        public int Narrations { get; private set; }
        public Uri? BaseAddress => new("https://fixture/");
        public List<string> Writes { get; }=[];
        public List<string> Retries { get; }=[];
        public bool FailFirstRender { get; init; }
        public MediaTimeline? LastTimeline { get; private set; }

        public async Task<HttpResponseMessage> SendAsync(Guid company,HttpMethod method,string uri,HttpContent? content,CancellationToken ct)
        {
            Assert.Equal(Company, company);
            Assert.Contains(Agent.ToString(),uri);
            object result;
            if (uri.EndsWith("/critique"))
            {
                var critique=await content!.ReadFromJsonAsync<MarketingRenderCritiqueRequest>(ct);
                Assert.True(critique!.AcceptsFrameTransfer);
                Assert.Equal(Job,critique.JobId);
                Assert.Equal(new string('e',64),critique.Sha256);
                Assert.Equal("Wishlist on Steam",critique.CallToAction);
                Critiques++;
                result=new MarketingRenderCritique(Guid.NewGuid(),Job,critique.Sha256,"Check the final invitation.",
                    [new(1_500_000,"The craft is visible","Hold the end card longer.")]);
            }
            else if (uri.Contains("/retry/"))
            {
                Retries.Add(uri);
                if (Retries.Count==1) return new(HttpStatusCode.ServiceUnavailable);
                result=new CaptureRenderJob(Job,"failed",null);
            }
            else if (Paged && uri.EndsWith($"/library/{asset:D}"))
                result=new CaptureLibrary([new(asset,"audio",new string('a',64),12_000_000),
                    new(Guid.NewGuid(),"audio",new string('d',64),7_000_000,"Older music.wav")]);
            else if (Production && uri.EndsWith("/plan"))
                result=new MarketingRecordingPlan(Guid.NewGuid(),"Docking trailer",new(30,"landscape",true,1920,1080,60),[new("Show docking","Follow the craft",30)]);
            else if (Production && uri.Contains("/manifest/"))
                result=new CaptureManifest(session,12_000_000,[
                    new("video","gameplay",[new(asset,new string('a',64),1_000_000,500_000,11_000_000,13)]),
                    new("audio","microphone",[],session,false)], [new(session,2_000_000,"source_capture_failed")]);
            else if (Production && uri.Contains("/preview/")) result=new {jpegBase64="fixture-decoded-jpeg",sourceTimeUs=3_500_000};
            else if (Production && uri.EndsWith("/cut"))
            {
                var input=await content!.ReadFromJsonAsync<MarketingRecordingCutRequest>(ct);
                Assert.Equal("en",input!.NarrationLanguage);
                var frame=Assert.Single(input.Frames!);
                Assert.Equal(new MarketingRecordingFrame(4000,"fixture-decoded-jpeg"),frame);
                result=new MarketingRecordingCut(Guid.NewGuid(),"Show the landing","landscape",[new(4000,8000,"Docking")],"Prepare for landing.",[]);
            }
            else if (Production && method==HttpMethod.Post && uri.EndsWith("/narration"))
            {
                var input=await content!.ReadFromJsonAsync<MarketingRecordingNarrationRequest>(ct);
                Assert.True(input!.ReviewedAndAcceptsProviderUse);
                Assert.Equal("en",input.Language);
                Assert.Equal("Prepare for landing.",input.Script);
                Narrations++;
                var wav=new ByteArrayContent(new byte[64]);
                wav.Headers.ContentType=new("audio/wav");
                return new(HttpStatusCode.OK) { Content=wav };
            }
            else if (Production && uri.Contains("/import/"))
            {
                Assert.Equal("audio/wav",content!.Headers.ContentType?.MediaType);
                result=new CaptureMedia(Guid.NewGuid(),"audio",new string('b',64),1_000_000);
            }
            else if (Production && uri.Contains("/music/"))
            {
                var input=await content!.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct);
                Assert.True(input.GetProperty("approved").GetBoolean());
                Assert.Equal("Gently rising strings",input.GetProperty("prompt").GetString());
                result=new CaptureMedia(Guid.NewGuid(),"audio",new string('c',64),30_000_000);
            }
            else if (LiveFlow && uri.Contains("/create/"))
            {
                var configuration=await content!.ReadFromJsonAsync<CaptureConfiguration>(ct);
                Assert.Equal((1280,720,50),(configuration!.Width,configuration.Height,configuration.Fps));
                result=new CaptureSession(session,"created");
            }
            else if (LiveFlow && uri.Contains("/start/")) result=new CaptureSession(session,"starting");
            else if (LiveFlow && uri.Contains("/stop/")) { stopping=true; result=new CaptureSession(session,"stopping"); }
            else if (LiveFlow && uri.Contains("/session/")) result=new CaptureSession(session,stopping ? "completed":"recording");
            else if (LiveFlow && uri.Contains("/manifest/")) result=new CaptureManifest(session,12_000_000,[
                new("audio","microphone",[new(asset,new string('a',64),0,0,6_000_000),
                    new(Guid.NewGuid(),new string('b',64),6_000_000,0,6_000_000)])]);
            else if (LiveFlow && uri.Contains("/job/")) result=new CaptureRenderJob(Job,"succeeded",new(new string('e',64),true));
            else if (LiveFlow && uri.Contains("/review/"))
            {
                if (method==HttpMethod.Post)
                {
                    var decision=await content!.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct);
                    Assert.Equal(new string('e',64),decision.GetProperty("sha256").GetString());
                    Reviewed=decision.GetProperty("approved").GetBoolean();
                }
                result=new {jobId=Job,sha256=new string('e',64),approved=Reviewed ? (bool?)true:null};
            }
            else if (method==HttpMethod.Post)
            {
                Writes.Add(uri);
                Assert.Contains("/render/",uri);
                LastTimeline=await content!.ReadFromJsonAsync<MediaTimeline>(ct);
                if (FailFirstRender && Writes.Count==1) return new(HttpStatusCode.ServiceUnavailable);
                result=new CaptureRenderJob(Job,LiveFlow ? "rendering":"failed",null);
            }
            else result = uri.Split('/')[^1] switch
            {
                "capabilities" => new CaptureCapabilities(true,[new("window-approved","gameplay","Fixture window","video")]),
                "sessions" => new CaptureSessionList(Production ? [new(session,"completed")]:[]),
                "library" => new CaptureLibrary([new(asset,"audio",new string('a',64),12_000_000)],Paged ? asset : null),
                "narration" => new MarketingRecordingNarrationConfiguration(true),
                _ => throw new InvalidOperationException(uri)
            };
            return new(HttpStatusCode.OK) { Content=JsonContent.Create(result) };
        }
    }
}

