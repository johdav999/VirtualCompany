using System.Collections;
using System.Net;
using System.Net.Http.Json;
using System.Resources;
using System.Text.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Shared.Contracts.Companies;
using VirtualCompany.Shared.Contracts.Finance;
using VirtualCompany.Web.Localization.Shared;
using VirtualCompany.Web.Pages;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;
public sealed class TestCompanyActivityTests
{
    private static readonly Guid Company=Guid.NewGuid(),Actor=Guid.NewGuid(),Run=Guid.NewGuid(),Preview=Guid.NewGuid(),Reset=Guid.NewGuid();
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    [Fact]
    public void Read_only_preview_requires_saved_fingerprint_and_deliberate_confirmation()
    {
        var h=new Handler();using var c=Context(h);var cut=RenderReset(c);cut.WaitForElement("details");Assert.Empty(h.Posts);Assert.Empty(cut.FindAll(".reset-confirm"));
        Button(cut,"Prepare current confirmation").Click();cut.WaitForElement("#activity-reset-confirm");Assert.True(cut.Find("button[type=submit]").HasAttribute("disabled"));
        cut.Find("#activity-reset-confirm").Change(true);cut.Find("form").Submit();cut.WaitForAssertion(()=>Assert.Contains("Committed stages 6 / 6",cut.Markup));
        var request=JsonSerializer.Deserialize<ConfirmTestCompanyResetRequest>(h.Posts.Last().Body,Json)!;Assert.Equal(new(Preview,"fingerprint-1",true),request);Assert.Single(h.Posts.Where(x=>x.Path.EndsWith("/resets")));Assert.Contains("Schedule history stays paused",cut.Markup);
    }
    [Fact]
    public void Lost_confirmation_restores_same_request_after_scope_change_and_never_prepares_another_reset()
    {
        var h=new Handler{LoseConfirmation=true};using var c=Context(h,out var module);
        var cut=RenderReset(c);Button(cut,"Prepare current confirmation").Click();cut.WaitForElement("#activity-reset-confirm").Change(true);cut.Find("form").Submit();cut.WaitForElement(".alert-warning button.btn-outline-danger");
        var original=JsonSerializer.Deserialize<ConfirmTestCompanyResetRequest>(h.Posts.Last().Body,Json)!;
        module.Setup<ConfirmTestCompanyResetRequest?>("read",a=>Equals(a.Arguments[1],Company)&&Equals(a.Arguments[2],"activity-reset-confirm")).SetResult(original);
        cut.SetParametersAndRender(p=>p.Add(x=>x.CompanyId,Guid.NewGuid()));cut.WaitForAssertion(()=>Assert.Empty(cut.FindAll(".alert-warning button.btn-outline-danger")));
        cut.SetParametersAndRender(p=>p.Add(x=>x.CompanyId,Company));cut.WaitForElement(".alert-warning button.btn-outline-danger");Button(cut,"Recover original confirmation").Click();
        cut.WaitForAssertion(()=>Assert.Equal(2,h.Posts.Count(x=>x.Path.EndsWith("/resets"))));Assert.Equal(h.Posts.First(x=>x.Path.EndsWith("/resets")),h.Posts.Last(x=>x.Path.EndsWith("/resets")));Assert.Single(h.Posts.Where(x=>x.Path.EndsWith("reset-previews")));
    }
    [Fact]
    public void Stale_preview_refusal_discards_confirmation_and_requires_another_saved_preview()
    {
        var h=new Handler{Conflict=true};using var c=Context(h);var cut=RenderReset(c);Button(cut,"Prepare current confirmation").Click();cut.WaitForElement("#activity-reset-confirm").Change(true);cut.Find("form").Submit();
        cut.WaitForAssertion(()=>Assert.Contains("Dependencies changed",cut.Markup));Assert.Empty(cut.FindAll(".reset-confirm"));Assert.Empty(cut.FindAll(".alert-warning button.btn-outline-danger"));
        Assert.Contains(c.JSInterop.Invocations.Where(x=>x.Identifier.EndsWith("clear")),x=>Equals(x.Arguments.Last(),"activity-reset-confirm"));
    }
    [Fact]
    public void Unsupported_preview_has_real_fresh_company_workflow_and_no_destructive_form()
    {
        var h=new Handler{Supported=false};using var c=Context(h);var cut=RenderReset(c);cut.WaitForElement("#fresh-name");Assert.Empty(cut.FindAll(".reset-confirm"));Assert.Contains("provider history",cut.Markup);Assert.Contains("Create a fresh company instead",cut.Markup);Assert.Empty(h.Posts);
    }
    [Fact]
    public void Interrupted_progress_recovers_exact_operation_and_keeps_stage_and_fence_explanations()
    {
        var h=new Handler{Interrupted=true};using var c=Context(h);var cut=RenderReset(c);cut.WaitForElement("[data-reset-id]");Assert.Contains("Committed stages 3 / 6",cut.Markup);Assert.Contains("does not resume workers",cut.Markup);
        Button(cut,"Recover this same reset").Click();cut.WaitForAssertion(()=>Assert.Contains("Committed stages 6 / 6",cut.Markup));Assert.Equal($"/api/test-companies/{Company:D}/resets/{Reset:D}/recover",Assert.Single(h.Posts).Path);
    }
    [Fact]
    public void Schedule_retains_polymorphic_inputs_utc_bounds_and_same_key_through_lost_response()
    {
        var h=new Handler{LoseSchedule=true};using var c=Context(h);var cut=c.RenderComponent<TestCompanySchedules>(p=>p.Add(x=>x.CompanyId,Company).Add(x=>x.UserId,Actor).Add(x=>x.Timezone,"Europe/Stockholm"));cut.WaitForAssertion(()=>Assert.False(cut.Find("fieldset").HasAttribute("disabled")));
        cut.Find("#activity-source").Change(Run.ToString());cut.Find("form").Submit();cut.WaitForElement(".alert-warning button");Button(cut,"Retry original command").Click();cut.WaitForAssertion(()=>Assert.Equal(2,h.Posts.Count));Assert.Equal(h.Posts[0],h.Posts[1]);
        var request=JsonSerializer.Deserialize<CreateTestCompanyScheduleRequest>(h.Posts[0].Body,Json)!;Assert.IsType<TestCompanyCustomerScheduleInput>(request.Settings.Input);Assert.Equal(DateTimeKind.Utc,request.Settings.Limits.StartsUtc.Kind);Assert.Equal(3,request.Settings.Limits.MaximumOccurrences);Assert.Contains("Europe/Stockholm",cut.Markup);Assert.Contains("reserved work",cut.Markup);Assert.Contains("customer_invoice",h.Posts[0].Body);
    }
    [Fact]
    public void Any_activity_panel_permission_loss_removes_all_private_panels_and_clears_actor_scope()
    {
        var h=new Handler();using var c=Context(h);c.Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().NavigateTo($"/settings/test-company/activity?companyId={Company}");var cut=c.RenderComponent<TestCompanyActivity>();cut.WaitForElement("#activity-source");cut.WaitForElement("[data-testid=test-company-reset] details");
        h.Denied=true;cut.Find("[data-testid=test-company-schedules] header button").Click();cut.WaitForAssertion(()=>Assert.Empty(cut.FindAll("[data-testid]")));Assert.Contains("Active owner access",cut.Markup);
        Assert.Contains(c.JSInterop.Invocations.Where(x=>x.Identifier.EndsWith("clearScope")),x=>x.Arguments.SequenceEqual(new object?[]{Actor,Company}));
    }
    [Fact]
    public void Failed_storage_stops_render_retries_and_refresh_restores_commands()
    {
        var h=new Handler();using var c=Context(h,out var module);
        var planned=module.Setup<TestCompanyResetRecoveryIntent?>("read",a=>Equals(a.Arguments.Last(),"activity-reset-recover"));planned.SetException(new Microsoft.JSInterop.JSException("Controlled storage failure"));
        var cut=c.RenderComponent<TestCompanyResetControls>(p=>p.Add(x=>x.CompanyId,Company).Add(x=>x.UserId,Actor));cut.WaitForAssertion(()=>Assert.Contains("Recovery storage is unavailable",cut.Markup));Assert.True(Button(cut,"Prepare current confirmation").HasAttribute("disabled"));
        Assert.Single(module.Invocations["read"].Where(x=>Equals(x.Arguments.Last(),"activity-reset-recover")));
        planned.SetResult(null);cut.Find("header button").Click();cut.WaitForAssertion(()=>Assert.False(Button(cut,"Prepare current confirmation").HasAttribute("disabled")));
    }
    [Fact]
    public void Activity_resources_cover_both_languages_with_matching_keys()
    {
        var manager=new ResourceManager(typeof(TestCompanyActivityResources));var en=manager.GetResourceSet(System.Globalization.CultureInfo.InvariantCulture,true,true)!.Cast<DictionaryEntry>().ToDictionary(x=>(string)x.Key,x=>(string)x.Value!);var sv=manager.GetResourceSet(System.Globalization.CultureInfo.GetCultureInfo("sv-SE"),true,true)!.Cast<DictionaryEntry>().ToDictionary(x=>(string)x.Key,x=>(string)x.Value!);Assert.Equal(en.Keys.Order(),sv.Keys.Order());Assert.All(sv.Values,x=>Assert.False(string.IsNullOrWhiteSpace(x)));
    }
    [Theory]
    [InlineData(true, HttpStatusCode.BadRequest)]
    [InlineData(true, HttpStatusCode.Conflict)]
    [InlineData(false, HttpStatusCode.BadRequest)]
    [InlineData(false, HttpStatusCode.Conflict)]
    public async Task Late_refusal_after_company_change_preserves_the_current_recovery_request(bool reset, HttpStatusCode refusal)
    {
        var h = new Handler { RejectCommand = refusal };
        DelayedRefusalTransport? delayed = null;
        using var c = Context(h, out var module, inner => delayed = new DelayedRefusalTransport(inner));
        var otherCompany = Guid.NewGuid();
        IRenderedComponent<TestCompanyResetControls>? resetPanel = null;
        IRenderedComponent<TestCompanySchedules>? schedulePanel = null;
        IRenderedFragment cut;
        if (reset)
        {
            resetPanel = RenderReset(c); cut = resetPanel;
            Button(resetPanel, "Prepare current confirmation").Click();
            cut.WaitForElement("#activity-reset-confirm").Change(true);
        }
        else
        {
            schedulePanel = c.RenderComponent<TestCompanySchedules>(p => p.Add(x => x.CompanyId, Company).Add(x => x.UserId, Actor));
            cut = schedulePanel;
            cut.WaitForAssertion(() => Assert.False(cut.Find("fieldset").HasAttribute("disabled")));
            cut.Find("#activity-source").Change(Run.ToString());
        }
        var submission = cut.Find("form").TriggerEventAsync("onsubmit", EventArgs.Empty);
        try
        {
            cut.WaitForAssertion(() => Assert.True(delayed!.Held));
            var kind = reset ? "activity-reset-confirm" : "activity-schedule";
            object retained;
            if (reset)
            {
                var confirmation = new ConfirmTestCompanyResetRequest(Guid.NewGuid(), "other-company-fingerprint", true);
                retained = confirmation;
                module.Setup<ConfirmTestCompanyResetRequest?>("read", call => Equals(call.Arguments[1], otherCompany) && Equals(call.Arguments[2], kind)).SetResult(confirmation);
                resetPanel!.SetParametersAndRender(p => p.Add(x => x.CompanyId, otherCompany));
            }
            else
            {
                var original = JsonSerializer.Deserialize<CreateTestCompanyScheduleRequest>(h.Posts.Single(x => x.Path.EndsWith("/schedules")).Body, Json)!;
                var create = original with { IdempotencyKey = "other-company-original-key" };
                retained = create;
                module.Setup<TestCompanyScheduleIntent?>("read", call => Equals(call.Arguments[1], otherCompany) && Equals(call.Arguments[2], kind)).SetResult(new("create", null, 0, create));
                schedulePanel!.SetParametersAndRender(p => p.Add(x => x.CompanyId, otherCompany));
            }
            cut.WaitForElement(".alert-warning button");
            delayed!.Release.TrySetResult();
            await submission;
            Assert.DoesNotContain(module.Invocations["clear"], call => Equals(call.Arguments[1], otherCompany));
            Assert.DoesNotContain(module.Invocations["clear"], call => Equals(call.Arguments[1], Company));
            Assert.DoesNotContain("The test company request was rejected", cut.Markup);

            h.RejectCommand = null;
            var retry = reset ? Button(resetPanel!, "Recover original confirmation") : Button(schedulePanel!, "Retry original command");
            Assert.False(retry.HasAttribute("disabled"));
            retry.Click();
            cut.WaitForAssertion(() => Assert.Contains(h.Posts, request => request.Path.Contains(otherCompany.ToString("D")) && request.Path.EndsWith(reset ? "/resets" : "/schedules")));
            var replay = h.Posts.Last();
            Assert.Equal(JsonSerializer.Serialize(retained, retained.GetType(), Json), replay.Body);
            Assert.Contains(module.Invocations["clear"], call => call.Arguments.SequenceEqual(new object?[] { Actor, otherCompany, kind }));
        }
        finally
        {
            delayed!.Release.TrySetResult();
            await submission;
        }
    }
    private static AngleSharp.Dom.IElement Button<T>(IRenderedComponent<T> c,string text)where T:Microsoft.AspNetCore.Components.IComponent=>c.FindAll("button").Single(x=>x.TextContent.Trim()==text);
    private static IRenderedComponent<TestCompanyResetControls> RenderReset(TestContext c){var cut=c.RenderComponent<TestCompanyResetControls>(p=>p.Add(x=>x.CompanyId,Company).Add(x=>x.UserId,Actor));cut.WaitForElement("details");cut.WaitForAssertion(()=>Assert.Contains(c.JSInterop.Invocations,x=>x.Identifier.EndsWith("read")),TimeSpan.FromSeconds(3));return cut;}
    private static TestContext Context(Handler h)=>Context(h,out _);
    private static TestContext Context(Handler h,out BunitJSModuleInterop module,Func<ICompanyApiTransport,ICompanyApiTransport>? decorate=null){var c=new TestContext().AddVirtualCompanyWebPresentationServices();c.JSInterop.Mode=JSRuntimeMode.Loose;module=c.JSInterop.SetupModule("./js/test-company-activity.js").SetupModule("createStore",_=>true);module.Mode=JSRuntimeMode.Loose;c.JSInterop.SetupModule("./js/test-company-controls.js").Mode=JSRuntimeMode.Loose;var http=new HttpClient(h){BaseAddress=new("https://example.test")};ICompanyApiTransport transport=new CompanyApiTransport(http);c.Services.AddSingleton(new TestCompanyApiClient(http,decorate?.Invoke(transport)??transport,false));c.Services.AddSingleton(new FinanceApiClient(http));c.Services.AddSingleton(new OnboardingApiClient(http));return c;}
    private sealed class DelayedRefusalTransport(ICompanyApiTransport inner) : ICompanyApiTransport
    {
        public Uri? BaseAddress => inner.BaseAddress;
        public bool Held { get; private set; }
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<HttpResponseMessage> SendAsync(Guid companyId, HttpMethod method, string uri, HttpContent? content, CancellationToken ct)
        {
            var response = await inner.SendAsync(companyId, method, uri, content, ct);
            if (!Held && method == HttpMethod.Post && (uri.EndsWith("/resets") || uri.EndsWith("/schedules")))
            {
                // The response is buffered before cancellation, but its completion
                // can reach the component after it has changed company context.
                Held = true;
                await Release.Task;
            }
            return response;
        }
    }
    private sealed class Handler:HttpMessageHandler
    {
        public bool Denied,Conflict,LoseConfirmation,LoseSchedule,Interrupted,Completed,Supported=true;public HttpStatusCode? RejectCommand;private TestCompanyScheduleDto? schedule;public List<(string Path,string Body)> Posts=[];
        private TestCompanyResetProgressDto Progress=>new(Reset,Company,Actor,1,2,Interrupted?"recovery_required":"completed",Interrupted?3:6,Interrupted?"reset_interrupted":null,Interrupted?"Reset remains fenced":null,Run,"fictional-services/1","fingerprint-1",DateTime.UtcNow,Interrupted?null:DateTime.UtcNow);
        private TestCompanyResetPreviewDto PreviewState=>new(null,Company,1,1,"fingerprint-1",Run,"fictional-services/1","definition",Supported,[new("mailbox.reset-isolation",Supported,"mailbox-fingerprint",["managed documents"],["audit and provider history"],Supported?[]:["provider history"])],Supported?[]:["provider history"],$"/api/test-companies/{Company}/fresh-companies",null);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)
        {
            var path=r.RequestUri!.AbsolutePath;if(path!="/api/auth/me"){Assert.Equal(r.RequestUri.Segments[3].Trim('/'),Assert.Single(r.Headers.GetValues("X-Company-Id")));Assert.NotEmpty(r.Headers.GetValues("X-Correlation-Id"));}
            if(Denied)return new(HttpStatusCode.Forbidden){Content=JsonContent.Create(new{detail="Owner access removed"})};object body;
            if(r.Method!=HttpMethod.Get){var raw=r.Content is null?"":await r.Content.ReadAsStringAsync(ct);Posts.Add((path,raw));
                if(RejectCommand is {} refusal&&(path.EndsWith("/resets")||path.EndsWith("/schedules")))return new(refusal){Content=new StringContent("The buffered command was refused.")};
                if(path.EndsWith("reset-previews"))body=PreviewState with{PreviewId=Preview,ExpiresUtc=DateTime.UtcNow.AddMinutes(15)};
                else if(path.EndsWith("/resets")){if(Conflict)return new(HttpStatusCode.Conflict){Content=JsonContent.Create(new{detail="Dependencies changed"})};if(LoseConfirmation){LoseConfirmation=false;throw new HttpRequestException("Lost acknowledgement");}Completed=true;body=Progress;}
                else if(path.EndsWith("/recover")){Interrupted=false;Completed=true;body=Progress;}
                else {if(LoseSchedule){LoseSchedule=false;throw new HttpRequestException("Lost acknowledgement");}var request=JsonSerializer.Deserialize<CreateTestCompanyScheduleRequest>(raw,Json)!;body=schedule=new TestCompanyScheduleDto(Guid.NewGuid(),Company,1,1,"paused","Europe/Stockholm",new("fictional-services",1,"hash"),request.Settings,DateTime.UtcNow.AddDays(1),0,null,null,[]);}
            }else body=path switch{
                "/api/auth/me"=>new CurrentUserContextViewModel{User=new(){Id=Actor},Memberships=[new(){CompanyId=Company,MembershipRole="owner",Status="active",IsTestCompany=true}],ActiveCompany=new(){CompanyId=Company,Timezone="Europe/Stockholm"}},
                var p when p.EndsWith("reset-preview")=>PreviewState,
                var p when p.EndsWith("/resets")=>Interrupted||Completed?new[]{Progress}:Array.Empty<TestCompanyResetProgressDto>(),
                var p when p.EndsWith("/execution")=>new TestCompanyExecutionDiagnosticsDto(Company,1,"active",false,[],[]),
                var p when p.EndsWith("schedules/capabilities")=>new[]{new TestCompanyScheduleCapabilityDto(new("customer_invoice",1,"hash"),true,"ready")},
                var p when p.EndsWith("/schedules")=>schedule is null?Array.Empty<TestCompanyScheduleDto>():new[]{schedule},
                var p when p.EndsWith("customer-invoices")=>new[]{new TestCompanyCustomerInvoiceRunDto(Run,Company,new("original",Guid.NewGuid(),1,73,new(2026,10,14),new(2026,11,14),"Retained draft",1,100,"domestic_25","standard","drafts"),"completed",DateTime.UtcNow,[])},
                var p when p.EndsWith("supplier-bills")=>Array.Empty<TestCompanySupplierBillRunDto>(),
                var p when p.EndsWith("customer-scenarios")=>Array.Empty<TestCompanyCustomerScenarioRunDto>(),
                var p when p.EndsWith("fresh-companies")=>Array.Empty<FreshTestCompanyOperationDto>(),
                var p when p.EndsWith("templates")=>Array.Empty<TestCompanyTemplateDto>(),
                _=>throw new InvalidOperationException(path)};
            return new(HttpStatusCode.OK){Content=JsonContent.Create(body)};
        }
    }
}


