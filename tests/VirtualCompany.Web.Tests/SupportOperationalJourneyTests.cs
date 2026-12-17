using System.Net;
using System.Net.Http.Json;
using System.Web;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Services;
using ApproveAndSendSupportReplyDraftRequest = VirtualCompany.Application.Support.ApproveAndSendSupportReplyDraftRequest;
using ReportPage = VirtualCompany.Web.Pages.Support.SupportOperationalReport;

namespace VirtualCompany.Web.Tests;

public sealed class SupportOperationalJourneyTests
{
    private static readonly Guid Company = Guid.NewGuid(), Case = Guid.NewGuid();
    [Fact]
    public async Task Typed_report_and_knowledge_client_preserves_scope_filters_and_correlation_rejects_empty_context()
    {
        var calls = 0;
        var client = Client(request => {
            calls++; Assert.Equal(Company.ToString(), request.Headers.GetValues("X-Company-Id").Single()); Assert.True(request.Headers.Contains("X-Correlation-Id"));
            var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
            Assert.Equal("waiting_internal",query["status"]); Assert.Equal("7-30d",query["ageBucket"]); Assert.Equal(Case.ToString(),query["contactId"]);
            return Json(Report());
        });
        await client.GetOperationalReportAsync(Company, new(Status:"waiting_internal",ContactId:Case,AgeBucket:"7-30d"));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetOperationalReportAsync(Guid.Empty,new())); Assert.Equal(1,calls);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Malformed_and_timed_out_reads_have_recovery_feedback(bool timeout)
    {
        var client = Client(_ => timeout ? throw new TaskCanceledException() : new(HttpStatusCode.OK) { Content = new StringContent("{invalid") });
        var error = await Assert.ThrowsAsync<SupportApiException>(() => client.GetOperationalReportAsync(Company,new()));
        Assert.Contains("Retry",error.Message);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Export_rereads_authorized_rows_and_never_downloads_revoked_cached_data(bool revoke)
    {
        using var context = Context(); var reads=0;
        context.Services.AddSingleton(Client(_ => { reads++; return reads>1 && revoke ? new(HttpStatusCode.Forbidden) : Json(Report() with { Cases=[Report().Cases.Single() with { Owner="Current "+reads }] }); }));
        var module=context.JSInterop.SetupModule("./js/reportDownload.js"); module.Mode=JSRuntimeMode.Loose;
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/support/reports?companyId={Company}&view=sla");
        var cut=context.RenderComponent<ReportPage>(); cut.WaitForAssertion(()=>Assert.Contains("Current 1",cut.Markup));
        cut.FindAll("button").Single(x=>x.TextContent=="Export CSV").Click();
        cut.WaitForAssertion(()=>Assert.Equal(2,reads));
        if(revoke) { cut.WaitForAssertion(()=>Assert.Contains("failed",cut.Markup)); Assert.DoesNotContain("Current 1",cut.Markup); Assert.Empty(module.Invocations); }
        else { cut.WaitForAssertion(()=>Assert.Single(module.Invocations["downloadReport"])); Assert.Contains("Current 2",(string)module.Invocations["downloadReport"].Single().Arguments[1]!); }
    }
    [Fact]
    public void CSV_preserves_case_denominator_deadline_asof_owner_and_formula_escaping()
    {
        var report=Report(); var csv=SupportReportCsv.Build(report);
        Assert.Contains("' =SUM(1,2)",csv); Assert.Contains("Specialist",csv); Assert.Contains(report.AsOfUtc.ToString("O"),csv);
        Assert.Equal(report.Cases.Count+1,csv.Split('\n',StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("Missing target",csv);
    }
    [Fact]
    public void Navigation_keeps_exact_month_report_filters_and_bounded_case_parent_rejects_foreign_or_external_returns()
    {
        var overview=DashboardRoutes.BuildMonthlyPath(Company,"customers",2026,9);
        var parent=SupportJourneyRoutes.Build("/support/reports?view=aging&status=waiting_internal&ageBucket=7-30d",Company,overview);
        var path=SupportJourneyRoutes.Record($"/support/cases/{Case}",Company,"http://local.test"+parent);
        var query=HttpUtility.ParseQueryString(new Uri("http://local.test"+path).Query);
        Assert.Equal(parent,query["supportReturnUrl"]); Assert.Equal(overview,query["returnUrl"]);
        var sibling=SupportJourneyRoutes.Record("/support/knowledge",Company,"http://local.test"+path);
        Assert.Equal(path,HttpUtility.ParseQueryString(new Uri("http://local.test"+sibling).Query)["supportReturnUrl"]);
        Assert.Null(SupportJourneyRoutes.NormalizeReturn(parent,Guid.NewGuid())); Assert.Null(SupportJourneyRoutes.NormalizeReturn("//evil.test/",Company));
        Assert.Null(SupportJourneyRoutes.NormalizeReturn($"/supporters?companyId={Company}",Company));
        var priority=$"/dashboard/priorities?companyId={Company}&lens=customers&key=support-case:{Case:N}";
        var source=path+"&priorityReturnUrl="+Uri.EscapeDataString(priority);
        Assert.Null(HttpUtility.ParseQueryString(new Uri("http://local.test"+SupportJourneyRoutes.Record("/support/knowledge",Company,"http://local.test"+source)).Query)["priorityReturnUrl"]);
        var queue=$"http://local.test/support?companyId={Company}&status=waiting_internal&priority=high&category=technical_issue&owner=mine&q=access";
        var reportScope=HttpUtility.ParseQueryString(new Uri("http://local.test"+SupportJourneyRoutes.Record("/support/reports?view=aging",Company,queue)).Query);
        Assert.Equal("waiting_internal",reportScope["status"]);Assert.Equal("high",reportScope["priority"]);Assert.Equal("technical_issue",reportScope["category"]);Assert.Equal("mine",reportScope["owner"]);Assert.Equal("access",reportScope["q"]);
    }
    [Fact]
    public void Report_empty_and_error_states_offer_recovery_without_stale_rows()
    {
        using var context=Context();context.Services.AddSingleton(Client(_=>Json(Report() with {Cases=[]})));
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/support/reports?companyId={Company}&view=aging");
        var cut=context.RenderComponent<ReportPage>();cut.WaitForAssertion(()=>Assert.Contains("No cases match this scope",cut.Markup));
        Assert.Contains("paused owners",cut.Markup);Assert.Contains("Back to support",cut.Markup);
    }
    private static TestContext Context()
    {
        var context=new TestContext().AddVirtualCompanyWebPresentationServices();
        context.Services.AddSingleton(new OnboardingApiClient(new HttpClient {BaseAddress=new("http://localhost/")},useOfflineMode:true));
        context.Services.AddSingleton(new AgentWorkApiClient(new CompanyApiTransport(new HttpClient(new Handler(_=>new(HttpStatusCode.NotFound){Content=JsonContent.Create(new{detail="No retained agent evidence in this reply-review fixture."})})){BaseAddress=new("http://localhost/")})));
        return context;
    }
    [Fact]
    public void Queue_shows_sender_review_before_reply_actions_and_collapses_mobile_filters()
    {
        using var context = Context();
        var pending = Report().Cases.Single();
        var closed = pending with { Case = pending.Case with { Id = Guid.NewGuid(), CaseNumber = "SUP-DONE", Status = "closed" } };
        var report = Report() with { Cases = [pending with { Case = pending.Case with { RequiresSenderReview = true } }, closed] };
        context.Services.AddSingleton(Client(_ => Json(report)));
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/support/cases?companyId={Company}");
        var cut = context.RenderComponent<VirtualCompany.Web.Pages.Support.SupportInbox>();
        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindAll("a[href$='#case-mail-evidence']"));
            Assert.NotNull(cut.Find("a[aria-label='Open SUP-DONE']"));
            Assert.Empty(cut.FindAll("button[aria-label^='Review reply for']"));
        });
        var toggle = cut.Find("button[aria-controls='queue-filter-form']");
        Assert.Equal("false", toggle.GetAttribute("aria-expanded"));
        toggle.Click();
        Assert.Equal("true", cut.Find("button[aria-controls='queue-filter-form']").GetAttribute("aria-expanded"));
        var senderSubject = cut.Find("a[href$='#case-mail-evidence']").Closest("tr")!.QuerySelector("button.queue-subject-button")!;
        Assert.False(senderSubject.HasAttribute("aria-expanded"));
        senderSubject.Click();
        Assert.EndsWith("#case-mail-evidence", context.Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public void Open_queue_refreshes_new_tickets_and_deliveries_without_resetting_the_view()
    {
        using var context = Context();
        var existing = Report().Cases.Single();
        existing = existing with { Case = existing.Case with { Source = "Discord" } };
        var email = existing with { Case = existing.Case with
        {
            Id = Guid.NewGuid(), CaseNumber = "SUP-EMAIL", Subject = "Magni email", Source = "Email"
        } };
        var delivery = existing with { Case = existing.Case with
        {
            Id = Guid.NewGuid(), CaseNumber = "SUP-DELIVERY", Subject = "Magni delivery", Status = "triaged"
        } };
        var newTicket = existing with { Case = existing.Case with
        {
            Id = Guid.NewGuid(), CaseNumber = "SUP-NEW", Subject = "New Magni ticket",
            UpdatedUtc = existing.Case.UpdatedUtc.AddMinutes(2)
        } };
        var delivered = delivery with { Case = delivery.Case with
        {
            Status = "waiting_for_customer", UpdatedUtc = existing.Case.UpdatedUtc.AddMinutes(1)
        } };
        var initial = Report() with { Cases = [existing, delivery, email] };
        var updated = initial with { Cases = [existing, delivered, newTicket, email] };
        var probeCount = 0;
        var draftReads = 0;
        context.Services.AddSingleton(Client(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(Company.ToString(), request.Headers.GetValues("X-Company-Id").Single());
            var path = request.RequestUri!.AbsolutePath;
            var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
            if (path == "/api/support/reports")
            {
                Assert.Equal("Magni", query["search"]);
                return Json(probeCount == 0 ? initial : updated);
            }
            if (path == "/api/support/cases")
            {
                Assert.Equal("updated", query["sortBy"]);
                Assert.Equal("1", query["take"]);
                probeCount++;
                return Json(new SupportCaseListResponse([newTicket.Case], updated.Cases.Count, new(3, 0, 0, 0, 0, 0)));
            }

            Assert.Equal($"/api/support/cases/{Case:D}", path);
            draftReads++;
            return Json(new
            {
                id = Case, existing.Case.Status, existing.Case.StatusLabel, existing.Case.UpdatedUtc,
                source = "Discord", messages = Array.Empty<object>(), replyDrafts = new[]
                {
                    new SupportReplyDraftDto(Guid.NewGuid(), Case, "Draft already under review.", "Helpful",
                        "needs_review", "Needs review", .6m, .7m, null, null, null, null, null, null, null, null,
                        existing.Case.UpdatedUtc, existing.Case.UpdatedUtc)
                }
            });
        }));
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo($"/support?companyId={Company}&q=Magni&sort=updated&source=discord");
        var url = navigation.Uri;
        var cut = context.RenderComponent<VirtualCompany.Web.Pages.Support.SupportInbox>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".queue-case-row").Count));
        cut.Find("button[aria-label='Review reply for SUP-1']").Click();
        cut.WaitForElement(".queue-reply-body");
        cut.Find("#support-search").Input("Unapplied search");

        cut.WaitForAssertion(() =>
        {
            var rows = cut.FindAll(".queue-case-row");
            Assert.Equal(3, rows.Count);
            Assert.Contains("SUP-NEW", rows[0].TextContent);
            Assert.Contains("Waiting for customer", rows[1].TextContent);
            Assert.DoesNotContain("SUP-EMAIL", cut.Find(".queue-table").TextContent);
            Assert.Contains("SUP-1", cut.Find(".queue-case-row--expanded").TextContent);
            Assert.Equal("Draft already under review.", cut.Find(".queue-reply-body").TextContent);
            Assert.Equal("Unapplied search", cut.Find("#support-search").GetAttribute("value"));
            Assert.Equal(1, draftReads);
            Assert.Equal(url, navigation.Uri);
        }, TimeSpan.FromSeconds(22));
    }

    [Theory]
    [InlineData("", "Discord,Email,Manual,Web form")]
    [InlineData("DISCORD", "Discord")]
    [InlineData("email", "Email")]
    [InlineData("manual", "Manual")]
    [InlineData("other", "Web form")]
    public void Queue_labels_and_filters_cases_by_applied_source(string source, string labels)
    {
        using var context = Context();
        var item = Report().Cases.Single();
        var report = Report() with
        {
            Cases = new[] { "Discord", " Email ", "Manual", "Web form" }.Select((channel, index) =>
                item with { Case = item.Case with { Id = Guid.NewGuid(), CaseNumber = $"SUP-{index + 1}", Source = channel } }).ToList()
        };
        context.Services.AddSingleton(Client(_ => Json(report)));
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo($"/support?companyId={Company}&source={source}");
        var cut = context.RenderComponent<VirtualCompany.Web.Pages.Support.SupportInbox>();
        var expected = labels.Split(',');
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(expected, cut.FindAll(".queue-source-badge").Select(badge => badge.TextContent.Trim()));
            Assert.Equal(expected.Length.ToString(), cut.Find(".queue-metric[data-view='open'] strong").TextContent.Trim());
            Assert.Equal(source.ToLowerInvariant(), cut.Find("#support-source").GetAttribute("value") ?? "");
        });

        cut.Find("#support-source").Change("email");
        cut.Find(".queue-tools form").Submit();
        Assert.Equal("email", HttpUtility.ParseQueryString(new Uri(navigation.Uri).Query)["source"]);
    }

    [Fact]
    public async Task Queue_reviews_a_single_row_and_approves_the_displayed_revision_without_opening_the_case()
    {
        using var context = Context();
        var emptyCase = Guid.NewGuid();
        var timestamp = new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);
        var draft = new SupportReplyDraftDto(Guid.NewGuid(), Case, "Use your original browser profile.", "Helpful",
            "needs_review", "Needs review", .6m, .7m, null, null, null, null, null, null, null, null, timestamp, timestamp);
        var source = Report().Cases.Single();
        var report = Report() with
        {
            Cases = [source with { Case = source.Case with { Source = "Discord" } },
                source with { Case = source.Case with { Id = emptyCase, CaseNumber = "SUP-EMPTY", Subject = "No draft case" } }]
        };
        var detailsRead = 0;
        var submissions = 0;
        var customerResponded = false;
        context.Services.AddSingleton(Client(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/support/reports") return Json(report);
            if (path == $"/api/support/cases/{emptyCase:D}") return Detail(emptyCase, []);
            if (path == $"/api/support/cases/{Case:D}")
            {
                detailsRead++;
                return submissions == 0 ? Detail(Case, [draft]) : Detail(Case,
                    [draft with { Status = "approved", DeliveryStatus = "sent", SentUtc = timestamp.AddMinutes(1) }],
                    customerResponded ? "new" : "waiting_for_customer");
            }

            Assert.True(request.Method == HttpMethod.Post, $"Unexpected request {request.Method} {request.RequestUri}.");
            Assert.Equal($"/api/support/reply-drafts/{draft.Id:D}/approve-and-send", path);
            Assert.Equal(Company.ToString(), request.Headers.GetValues("X-Company-Id").Single());
            var command = request.Content!.ReadFromJsonAsync<ApproveAndSendSupportReplyDraftRequest>().GetAwaiter().GetResult()!;
            Assert.Equal(draft.UpdatedUtc, command.ReviewedDraftUpdatedUtc);
            Assert.Null(command.Delivery.ToEmail);
            submissions++;
            return Detail(Case, [draft with { Status = "approved", DeliveryRequested = true }]);
        }));
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo($"/support?companyId={Company}");
        var cut = context.RenderComponent<VirtualCompany.Web.Pages.Support.SupportInbox>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".queue-case-row").Count));
        Assert.Equal(0, detailsRead);
        Assert.Empty(cut.FindAll(".queue-reply-panel"));

        cut.FindAll(".queue-subject-button").Last().Click();
        cut.WaitForAssertion(() => Assert.Contains("No reply draft", cut.Find(".queue-reply-panel").TextContent, StringComparison.OrdinalIgnoreCase));
        Assert.Empty(cut.FindAll(".queue-send"));
        cut.Find("button[aria-label='Review reply for SUP-1']").Click();
        cut.WaitForAssertion(() => Assert.Contains(draft.DraftBody, cut.Find(".queue-reply-body").TextContent));
        Assert.Single(cut.FindAll(".queue-reply-row"));
        Assert.Contains("SUP-1", cut.Find(".queue-case-row--expanded").TextContent);
        Assert.Contains("Private Discord ticket", cut.Find(".queue-reply-panel").TextContent);

        var approve = cut.Find(".queue-case-row--expanded .queue-send");
        Assert.Equal("Approve and send", approve.TextContent.Trim());
        var delivery = approve.TriggerEventAsync("onclick", new MouseEventArgs());
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(1, submissions);
            Assert.Contains("Delivery requested", cut.Find(".queue-reply-panel").TextContent);
            Assert.Empty(cut.FindAll(".queue-send"));
        });
        cut.WaitForAssertion(() => Assert.Contains("Delivery confirmed.", cut.Find(".queue-reply-panel").TextContent),
            TimeSpan.FromSeconds(8));
        await delivery;
        Assert.Contains("Waiting for customer", cut.Find(".queue-case-row--expanded").TextContent);
        Assert.Empty(cut.FindAll(".queue-customer-reply"));
        customerResponded = true;
        cut.Find(".queue-reply-refresh").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Latest customer reply", cut.Find(".queue-customer-reply").TextContent);
            Assert.Contains("That fixed it for me.", cut.Find(".queue-customer-reply").TextContent);
        });
        Assert.Equal(1, submissions);
        Assert.Equal("/support", new Uri(navigation.Uri).AbsolutePath);

        HttpResponseMessage Detail(Guid id, SupportReplyDraftDto[] drafts, string status = "new") =>
            Json(new SupportCaseDetailResponse(
                id, id == Case ? "SUP-1" : "SUP-EMPTY", "Customer question", "Summary", null, status, status,
                "normal", "Normal", "general_question", "General question", "Discord", null, null, null, null,
                null, null, null, null, null, null, null, null, null, null, null,
                false, false, false, false, [], timestamp, timestamp, customerResponded ?
                [new SupportMessageDto(Guid.NewGuid(), "outbound", "discord", "support", null, draft.DraftBody,
                    timestamp.AddMinutes(1), null, null, null),
                 new SupportMessageDto(Guid.NewGuid(), "inbound", "discord", "customer", null, "That fixed it for me.",
                    timestamp.AddMinutes(2), null, null, null)] : [], [], drafts, [], [],
                new SupportCaseContextSummary(id, null, null, null, [], 0, "Unmatched")));
    }

    [Fact]
    public void Case_opens_on_the_latest_reply_and_keeps_edits_when_switching_sections()
    {
        using var context = Context();
        var updated = new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);
        var current = new SupportReplyDraftDto(Guid.NewGuid(), Case, "Latest reply", "Helpful", "needs_review", "Needs review",
            .6m, .7m, "Confirm the browser version with the customer.", """[{"trusted":true,"label":"Product support guide"}]""",
            null, null, null, null, null, null, updated, updated);
        var earlier = current with { Id = Guid.NewGuid(), DraftBody = "Previous reply", UpdatedUtc = updated.AddMinutes(-15) };
        var submissions = 0;
        var inbound = new SupportMessageDto(Guid.NewGuid(), "inbound", "email", "customer@example.com", null,
            "The application exits on launch.", updated.AddMinutes(-30), null, null, null);
        context.Services.AddSingleton(Client(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/knowledge")) return Json(new SupportKnowledgeContext(Case, [], [], [], 0, "Review sources."));
            if (path.EndsWith("/assignees")) return Json(Array.Empty<SupportAssigneeOptionDto>());
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal($"/api/support/reply-drafts/{current.Id:D}/approve-and-send", path);
                var submission = request.Content!.ReadFromJsonAsync<ApproveAndSendSupportReplyDraftRequest>().GetAwaiter().GetResult()!;
                Assert.Equal(updated, submission.ReviewedDraftUpdatedUtc);
                Assert.Equal("customer@example.com", submission.Delivery.ToEmail);
                Assert.False(submission.Delivery.ResolveAfterSend);
                submissions++;
                current = current with { Status = "approved", StatusLabel = "Approved", DeliveryRequested = true };
            }
            return Json(new SupportCaseDetailResponse(
                Case, "SUP-LAYOUT", "Application exits", inbound.Body, null, "new", "New", "normal", "Normal",
                "technical_issue", "Technical issue", "email", null, null, null, null, null, null, null, null,
                "Example customer", null, "customer@example.com", Guid.NewGuid(), null, updated.AddHours(1), updated.AddDays(1),
                false, false, false, false, ["resolve"], updated, updated, [inbound], [], [earlier, current], [], [],
                new SupportCaseContextSummary(Case, null, null, null, [], 0, "Unmatched")));
        }));
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/support/cases/{Case}?companyId={Company}");
        var cut = context.RenderComponent<VirtualCompany.Web.Pages.Support.SupportCaseDetail>(parameters => parameters.Add(page => page.CaseId, Case));
        cut.WaitForElement(".case-reply");

        var editor = cut.Find(".case-reply textarea");
        Assert.Equal("Latest reply", editor.GetAttribute("value") ?? editor.TextContent.Trim());
        Assert.Contains("Product support guide", cut.Find(".case-reply .case-draft-sources").TextContent);
        Assert.False(cut.Find(".case-main > details").HasAttribute("open"));
        Assert.Empty(cut.FindAll(".case-main .case-timeline"));
        cut.Find($"#support-draft-{current.Id:D}").Input("Edited reply");
        cut.Find("[data-testid='case-section-Conversation']").Click();
        Assert.Contains(inbound.Body, cut.Find(".case-timeline").TextContent);
        cut.Find("[data-testid='case-section-Reply']").Click();
        editor = cut.Find(".case-reply textarea");
        Assert.Equal("Edited reply", editor.GetAttribute("value") ?? editor.TextContent.Trim());
        Assert.True(cut.FindAll(".case-reply button").Single(button => button.TextContent.Trim() == "Approve and send").HasAttribute("disabled"));
        cut.Find($"#support-draft-{current.Id:D}").Input("Latest reply");
        cut.FindAll(".case-reply button").Single(button => button.TextContent.Trim() == "Approve and send").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(1, submissions);
            Assert.Contains("Delivery requested", cut.Find(".case-reply").TextContent);
            Assert.DoesNotContain("Request delivery", cut.Find(".case-reply").TextContent);
        });
    }

    [Fact]
    public void Unsaved_reply_cannot_be_approved_and_rejection_remains_in_durable_history()
    {
        using var context=Context();
        var draft=new SupportReplyDraftDto(Guid.NewGuid(),Case,"Recorded reply","Helpful","needs_review","Needs review",.6m,.7m,null,"[]",null,null,null,null,null,null,DateTime.UtcNow,DateTime.UtcNow);
        var saved=false;
        context.Services.AddSingleton(Client(request=>{
            var path=request.RequestUri!.AbsolutePath;
            if(request.Method==HttpMethod.Put) { draft=draft with {DraftBody="Reviewed reply"}; saved=true; return Json(draft); }
            if(path.EndsWith("/reject")) { draft=draft with {Status="rejected",StatusLabel="Rejected"}; return Json(draft); }
            if(path.EndsWith("/knowledge")) return Json(new SupportKnowledgeContext(Case,[],[],[],0,"No trusted evidence"));
            if(path.EndsWith("/assignees")) return Json(Array.Empty<SupportAssigneeOptionDto>());
            return Json(new {id=Case,caseNumber="SUP-REVIEW",subject="Review case",summary="Customer question",status="new",statusLabel="New",priority="normal",priorityLabel="Normal",category="general_question",categoryLabel="General question",source="manual",assignedAgentId=Guid.NewGuid(),allowedActions=new[]{"assign"},createdUtc=DateTime.UtcNow,updatedUtc=DateTime.UtcNow,messages=Array.Empty<object>(),events=Array.Empty<object>(),replyDrafts=new[]{draft},refundRequests=Array.Empty<object>(),knowledgeGaps=Array.Empty<object>(),context=new SupportCaseContextSummary(Case,null,null,null,[],0,"Unmatched")});
        }));
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/support/cases/{Case}?companyId={Company}");
        var cut=context.RenderComponent<VirtualCompany.Web.Pages.Support.SupportCaseDetail>(p=>p.Add(x=>x.CaseId,Case));
        cut.WaitForAssertion(()=>Assert.Contains("Recorded reply",cut.Markup));
        cut.Find($"#support-draft-{draft.Id:D}").Input("Reviewed reply");
        Assert.True(cut.FindAll("button").Single(x=>x.TextContent.Trim()=="Approve and send").HasAttribute("disabled"));
        cut.FindAll("button").Single(x=>x.TextContent=="Save draft").Click();
        cut.WaitForAssertion(()=>Assert.True(saved));
        cut.FindAll("button").Single(x=>x.TextContent=="Reject").Click();
        cut.WaitForAssertion(()=>Assert.Contains("Rejected",cut.Markup));
        Assert.Contains("Reviewed reply",cut.Markup); Assert.DoesNotContain("Request delivery",cut.Markup);
    }
    private static SupportApiClient Client(Func<HttpRequestMessage,HttpResponseMessage> action) => new(new HttpClient(new Handler(request =>
    {
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Get && path == "/api/support/intake/queue")
            return Json(new VirtualCompany.Shared.Contracts.Support.SupportIntakeQueue([], [], 0, 0));
        if (request.Method == HttpMethod.Get && path == $"/api/support/intake/cases/{Case:D}")
            return Json(new VirtualCompany.Shared.Contracts.Support.SupportIntakeCaseEvidence([], []));
        return action(request);
    })){BaseAddress=new("http://localhost/")});
    private static SupportOperationalReport Report() => new(Company,"sla",new(2026,10,2,12,0,0,DateTimeKind.Utc),
        new("Europe/Stockholm",new(8,0),new(17,0),[DayOfWeek.Monday],[]),"Current unresolved cases","Waiting and paused owners do not pause targets.",
        [new(new(Case,"SUP-1"," =SUM(1,2)","waiting_internal","Waiting internally","high","High","general_question","General question","manual","Customer",null,null,null,null,new(2026,9,20,12,0,0,DateTimeKind.Utc),new(2026,10,2,11,0,0,DateTimeKind.Utc),null,new(2026,10,2,13,0,0,DateTimeKind.Utc),true,false,false,false),"Specialist",288,"7-30d",new(2026,10,2,13,0,0,DateTimeKind.Utc),true,true)],1,0,1,0,0,1,[new("7-30d","7–30 days",1)]);
    private static HttpResponseMessage Json<T>(T data)=>new(HttpStatusCode.OK){Content=JsonContent.Create(data)};
    private sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> action):HttpMessageHandler
    {protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>Task.FromResult(action(request));}
}
