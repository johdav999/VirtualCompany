using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Shared.Contracts.Chat;
using VirtualCompany.Web.Components.Agents;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class SharedAgentChatStreamingTests
{
    private const string Waiting = "[data-testid='agent-chat-awaiting-reply']";

    [Fact]
    public void Conversation_is_visible_while_browser_setup_and_activity_are_pending()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var module = context.JSInterop.SetupModule("./js/shared-agent-chat.js?v=20261206");
        var setup = module.SetupVoid("setupPanel", _ => true);
        var activity = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new ChatTransport { ActivityGate = activity.Task };
        transport.SaveReply();
        context.Services.AddSingleton(new SharedAgentChatApiClient(transport, offline: false));
        try
        {
            var cut = context.RenderComponent<SharedAgentChatPanel>(p => p
                .Add(x => x.CompanyId, transport.CompanyId)
                .Add(x => x.Visible, true));

            cut.WaitForElement("textarea");
            Assert.Contains("Available cash is SEK 200.", cut.Markup);
            Assert.DoesNotContain("Loading the conversation", cut.Markup);
            Assert.Single(module.Invocations["setupPanel"]);
        }
        finally
        {
            setup.SetVoidResult();
            activity.SetResult();
        }
    }

    [Fact]
    public void Stalled_conversation_shows_retry_and_the_next_read_can_load()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var transport = new ChatTransport { HoldFirstConversationRead = true };
        context.Services.AddSingleton(new SharedAgentChatApiClient(transport, offline: false, readTimeout: TimeSpan.FromMilliseconds(100)));
        var cut = context.RenderComponent<SharedAgentChatPanel>(p => p
            .Add(x => x.CompanyId, transport.CompanyId)
            .Add(x => x.Visible, true));

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Try again", cut.Find(".shared-agent-chat__notice button").TextContent);
            Assert.DoesNotContain("Loading the conversation", cut.Markup);
        });
        cut.Find(".shared-agent-chat__notice button").Click();
        cut.WaitForElement("textarea");
        Assert.Empty(cut.FindAll(".shared-agent-chat__notice button"));
    }

    [Fact]
    public void Saved_invoice_reply_renders_the_evidence_card_instead_of_the_fallback_prose()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var invoiceId = Guid.NewGuid();
        var transport = new ChatTransport
        {
            SavedInvoices = new(new DateOnly(2026, 12, 5), 2, "Example customer",
                [new("SEK", 188m), new("EUR", 150m)],
                [new(invoiceId, "1", "Example customer", new DateOnly(2026, 6, 11), 177, 188m, "SEK"),
                 new(Guid.NewGuid(), "3", "Example customer", new DateOnly(2026, 6, 15), 173, 150m, "EUR")])
        };
        context.Services.AddSingleton(new SharedAgentChatApiClient(transport, offline: false));
        var cut = context.RenderComponent<SharedAgentChatPanel>(p => p
            .Add(x => x.CompanyId, transport.CompanyId)
            .Add(x => x.Visible, true));

        var card = cut.WaitForElement("[data-testid='chat-overdue-invoices']");
        Assert.Contains("Overdue customer invoices", card.TextContent);
        Assert.Contains("Total outstanding", card.TextContent);
        Assert.Contains("2 invoices", card.TextContent);
        Assert.Single(card.QuerySelectorAll(".chat-invoice-card__icon svg"));
        Assert.Equal(2, card.QuerySelectorAll("dd").Length);
        Assert.Equal(2, card.QuerySelectorAll("li").Length);
        Assert.Contains("177 days overdue", card.TextContent);
        Assert.Contains($"/finance/invoices/{invoiceId:D}", card.QuerySelector("li a")!.GetAttribute("href"));
        Assert.Contains("bucket=overdue", card.QuerySelector("footer a")!.GetAttribute("href"));
        Assert.DoesNotContain("Available cash is SEK 200.", cut.Markup);
        Assert.Empty(context.Services.GetRequiredService<FakeNavigationManager>().History);
    }

    [Theory]
    [InlineData("stream")]
    [InlineData("poll")]
    [InlineData("switch off")]
    [InlineData("preference off")]
    [InlineData("left workspace")]
    [InlineData("background tab")]
    public async Task Overdue_reply_respects_navigation_choice_and_workspace(string scenario)
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var module = context.JSInterop.SetupModule("./js/shared-agent-chat.js?v=20261206");
        module.Setup<bool>("readAutoOpenPages", _ => true).SetResult(scenario != "preference off");
        module.Setup<bool>("isVisiblePage", _ => true).SetResult(scenario != "background tab");

        var cutoff = new DateOnly(2026, 12, 5);
        var transport = new ChatTransport
        {
            SavedInvoices = new(cutoff, 0, null, [], []),
            OnlyPublishInvoicesOnCompletion = true,
            StreamingUnavailable = scenario == "poll"
        };
        context.Services.AddSingleton(new SharedAgentChatApiClient(transport, offline: false));
        var navigation = context.Services.GetRequiredService<FakeNavigationManager>();
        var cut = context.RenderComponent<SharedAgentChatPanel>(p => p
            .Add(x => x.CompanyId, transport.CompanyId)
            .Add(x => x.Visible, true));

        var toggle = cut.WaitForElement("input[role='switch']:not([disabled])");
        Assert.Equal(scenario != "preference off", toggle.HasAttribute("checked"));
        cut.Find("textarea").Input("Show overdue customer invoices");
        cut.Find("form").Submit();
        await transport.Connected.Task.WaitAsync(TimeSpan.FromSeconds(8));

        if (scenario == "switch off")
        {
            cut.Find("input[role='switch']").Change(false);
            Assert.False(cut.Find("input[role='switch']").HasAttribute("checked"));
            Assert.False(Assert.IsType<bool>(Assert.Single(module.Invocations["rememberAutoOpenPages"]).Arguments[1]));
        }
        else if (scenario == "left workspace")
        {
            var origin = navigation.Uri;
            await cut.InvokeAsync(() => navigation.NavigateTo("/sales"));
            await cut.InvokeAsync(() => navigation.NavigateTo(origin));
        }

        if (scenario == "poll")
        {
            transport.SaveReply();
        }
        else
        {
            await transport.UpdateAsync("No overdue customer invoices.", CancellationToken.None);
            cut.WaitForElement("[aria-busy='true'][data-chat-entry^='message-']");
            Assert.DoesNotContain(navigation.History, entry => entry.Uri.Contains("/finance/receivables-aging", StringComparison.Ordinal));
            await transport.CompleteAsync(CancellationToken.None);
        }

        var expectedPath = $"/finance/receivables-aging?bucket=overdue&asOfDate=2026-12-05&companyId={transport.CompanyId:D}";
        var card = cut.WaitForElement("[data-testid='chat-overdue-invoices']", TimeSpan.FromSeconds(15));
        Assert.Equal(expectedPath, card.QuerySelector("footer a")!.GetAttribute("href"));

        if (scenario is "stream" or "poll")
        {
            cut.WaitForAssertion(() => Assert.EndsWith(expectedPath, navigation.Uri));
            await cut.InvokeAsync(() => navigation.NavigateTo("/sales"));
            cut.SetParametersAndRender(p => p.Add(x => x.Visible, false));
            cut.SetParametersAndRender(p => p.Add(x => x.Visible, true));
            Assert.Single(navigation.History, entry => entry.Uri.Contains("/finance/receivables-aging", StringComparison.Ordinal));
        }
        else
        {
            Assert.DoesNotContain(navigation.History, entry => entry.Uri.Contains("/finance/receivables-aging", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Only_the_current_reply_can_open_its_approval(bool hasNewApproval, bool autoOpen)
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var module = context.JSInterop.SetupModule("./js/shared-agent-chat.js?v=20261206");
        module.Setup<bool>("readAutoOpenPages", _ => true).SetResult(autoOpen);
        module.Setup<bool>("isVisiblePage", _ => true).SetResult(true);

        var oldApproval = Guid.NewGuid();
        var newApproval = Guid.NewGuid();
        var transport = new ChatTransport
        {
            HistoricalApprovalId = oldApproval,
            SavedApprovalId = hasNewApproval ? newApproval : null
        };
        context.Services.AddSingleton(new SharedAgentChatApiClient(transport, offline: false));
        var navigation = context.Services.GetRequiredService<FakeNavigationManager>();
        var oldPath = $"/approvals?companyId={transport.CompanyId:D}&approvalId={oldApproval:D}";
        var newPath = $"/approvals?companyId={transport.CompanyId:D}&approvalId={newApproval:D}";
        navigation.NavigateTo(oldPath);

        var cut = context.RenderComponent<SharedAgentChatPanel>(p => p
            .Add(x => x.CompanyId, transport.CompanyId)
            .Add(x => x.Visible, true));

        cut.WaitForElement("input[role='switch']:not([disabled])");
        cut.Find("textarea").Input(hasNewApproval ? "Send the invoice 2 email" : "Prepare the invoice 2 email");
        cut.Find("form").Submit();
        await transport.Connected.Task.WaitAsync(TimeSpan.FromSeconds(8));
        await transport.UpdateAsync("Preparing an email for invoice 2.", CancellationToken.None);
        cut.WaitForElement("[aria-busy='true'][data-chat-entry^='message-']");
        Assert.EndsWith(oldPath, navigation.Uri);

        await transport.CompleteAsync(CancellationToken.None);
        var currentReply = cut.WaitForElement($"[data-chat-entry='message-{transport.ReplyId:D}']:not([aria-busy='true'])");
        var reviewLink = currentReply.QuerySelector("a[href*='approvalId=']");
        if (hasNewApproval)
            Assert.Equal(newPath, reviewLink?.GetAttribute("href"));
        else
            Assert.Null(reviewLink);

        cut.WaitForAssertion(() => Assert.EndsWith(hasNewApproval && autoOpen ? newPath : oldPath, navigation.Uri));
        Assert.Single(navigation.History, entry => entry.Uri.EndsWith(oldPath, StringComparison.Ordinal));
    }

    [Fact]
    public void Saved_invoice_follow_up_displays_the_record_links_and_recommendations()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var dueDate = new DateOnly(2026, 11, 25);
        var invoiceId = Guid.NewGuid();
        var transport = new ChatTransport
        {
            SavedFollowUp = new(new DateOnly(2026, 12, 5), 1,
                [new(invoiceId, "101", "Example customer", dueDate, 188m, "SEK", "unpaid", "Resolve the open dispute."),
                 new(Guid.NewGuid(), "102", "Example customer", dueDate, 150m, "SEK", "partially_paid", "Review the reminder draft.")])
        };
        context.Services.AddSingleton(new SharedAgentChatApiClient(transport, offline: false));
        var cut = context.RenderComponent<SharedAgentChatPanel>(p => p
            .Add(x => x.CompanyId, transport.CompanyId)
            .Add(x => x.Visible, true));

        var card = cut.WaitForElement("[data-testid='chat-invoice-follow-up']");
        var rows = card.QuerySelectorAll(".chat-invoice-follow-up__rows > li");
        Assert.Contains("Invoice next steps", card.TextContent);
        Assert.Equal(2, rows.Length);
        Assert.Contains("Resolve the open dispute.", rows[0].TextContent);
        Assert.Contains("Review the reminder draft.", rows[1].TextContent);
        Assert.Contains($"/finance/invoices/{invoiceId:D}", rows[0].QuerySelector("a")!.GetAttribute("href"));
        Assert.NotEmpty(card.QuerySelectorAll("svg"));
        var fullReply = card.QuerySelector("details")!;
        Assert.False(fullReply.HasAttribute("open"));
        Assert.Contains("The reminder draft is awaiting approval.", fullReply.TextContent);
    }

    [Fact]
    public void System_activity_and_approval_replies_keep_their_context_and_actions()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var transport = new ChatTransport { IncludeStatusMessages = true };
        context.Services.AddSingleton(new SharedAgentChatApiClient(transport, offline: false));
        var cut = context.RenderComponent<SharedAgentChatPanel>(p => p
            .Add(x => x.CompanyId, transport.CompanyId)
            .Add(x => x.Visible, true));

        var system = cut.WaitForElement(".chat-entry--system .chat-entry__bubble");
        Assert.Contains("A reply could not be generated.", system.TextContent);
        Assert.Single(system.QuerySelectorAll("svg[aria-hidden='true']"));
        var activity = cut.WaitForElement("[data-chat-entry='work-activity'] .chat-entry__bubble");
        Assert.Contains("Blocked", activity.TextContent);
        Assert.Contains("Open agent profile", activity.QuerySelector("a")!.TextContent);
        Assert.NotEmpty(activity.QuerySelectorAll("svg[aria-hidden='true']"));
        var approval = cut.Find("a[href*='approvalId=']");
        Assert.Contains("Review approval", approval.TextContent);
        Assert.Contains("This action is awaiting approval.", approval.Closest(".chat-entry__bubble")!.TextContent);
    }

    [Fact]
    public async Task Answer_arrives_incrementally_and_the_saved_reply_replaces_the_preview()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var transport = new ChatTransport { AgentName = "Inez" };
        context.Services.AddSingleton(new SharedAgentChatApiClient(transport, offline: false));
        var cut = context.RenderComponent<SharedAgentChatPanel>(p => p
            .Add(x => x.CompanyId, transport.CompanyId)
            .Add(x => x.Visible, true));

        cut.WaitForElement("textarea").Input("What is our cash balance?");
        cut.Find("form").Submit();

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await transport.Connected.Task.WaitAsync(deadline.Token);
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Waiting for a reply", cut.Find(Waiting).TextContent);
            Assert.Equal(3, cut.FindAll($"{Waiting} .shared-agent-chat__waiting-dots > span").Count);
        });
        var reply = $"[data-chat-entry='message-{transport.ReplyId:D}']";
        await transport.ReportProgressAsync(SharedAgentChatProgressPhase.Routing, deadline.Token);
        cut.WaitForAssertion(() => Assert.Contains("Choosing the right agent", cut.Find(Waiting).TextContent));
        await transport.ReportProgressAsync(SharedAgentChatProgressPhase.ReviewingRequest, deadline.Token);
        cut.WaitForAssertion(() => Assert.Contains("Inez is reviewing your request", cut.Find(Waiting).TextContent));
        await transport.ReportProgressAsync(SharedAgentChatProgressPhase.CheckingRecords, deadline.Token);
        cut.WaitForAssertion(() => Assert.Contains("Inez is checking available records", cut.Find(Waiting).TextContent));
        await transport.ReportProgressAsync(SharedAgentChatProgressPhase.PreparingReply, deadline.Token);
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Inez is preparing a reply", cut.Find(Waiting).TextContent);
            Assert.Empty(cut.FindAll(reply));
        });

        await transport.UpdateAsync("Available cash is", deadline.Token);
        cut.WaitForAssertion(() =>
        {
            Assert.Equal("true", cut.Find(reply).GetAttribute("aria-busy"));
            Assert.Equal("Available cash is", cut.Find($"{reply} .chat-entry__bubble p").TextContent.Trim());
            Assert.Single(cut.FindAll($"{reply} .chat-entry__bubble svg[aria-hidden='true']"));
            Assert.Empty(cut.FindAll(Waiting));
        });

        await transport.UpdateAsync("Available cash is SEK", deadline.Token);
        cut.WaitForAssertion(() =>
            Assert.Equal("Available cash is SEK", cut.Find($"{reply} .chat-entry__bubble p").TextContent.Trim()));

        await transport.CompleteAsync(deadline.Token);
        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindAll(reply));
            Assert.Null(cut.Find(reply).GetAttribute("aria-busy"));
            Assert.Equal("Available cash is SEK 200.", cut.Find($"{reply} .chat-entry__bubble p").TextContent.Trim());
        });
    }

    [Fact]
    public async Task Waiting_indicator_clears_for_the_matching_saved_reply_when_streaming_is_unavailable()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var transport = new ChatTransport { StreamingUnavailable = true };
        context.Services.AddSingleton(new SharedAgentChatApiClient(transport, offline: false));
        var cut = context.RenderComponent<SharedAgentChatPanel>(p => p
            .Add(x => x.CompanyId, transport.CompanyId)
            .Add(x => x.Visible, true));

        cut.WaitForElement("textarea").Input("What is our cash balance?");
        cut.Find("form").Submit();
        await transport.Connected.Task.WaitAsync(TimeSpan.FromSeconds(8));
        cut.WaitForAssertion(() => Assert.Contains("Waiting for a reply", cut.Find(Waiting).TextContent));

        transport.SaveReply();
        cut.SetParametersAndRender(p => p.Add(x => x.Visible, false));
        cut.SetParametersAndRender(p => p.Add(x => x.Visible, true));
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll(Waiting));
            Assert.Single(cut.FindAll($"[data-chat-entry='message-{transport.ReplyId:D}']"));
        });
    }

    private sealed class ChatTransport : ICompanyApiTransport
    {
        private readonly Pipe pipe = new();
        private readonly Guid sender = Guid.NewGuid();
        private readonly Guid agent = Guid.NewGuid();
        private volatile bool complete;
        private int conversationReads;

        public Guid CompanyId { get; } = Guid.NewGuid();
        public Guid ReplyId { get; } = Guid.NewGuid();
        public string AgentName { get; init; } = "Laura";
        public bool StreamingUnavailable { get; init; }
        public bool OnlyPublishInvoicesOnCompletion { get; init; }
        public bool IncludeStatusMessages { get; init; }
        public Task ActivityGate { get; init; } = Task.CompletedTask;
        public bool HoldFirstConversationRead { get; init; }
        public Guid? HistoricalApprovalId { get; init; }
        public Guid? SavedApprovalId { get; init; }
        public SharedAgentChatOverdueInvoices? SavedInvoices { get; init; }
        public SharedAgentChatInvoiceFollowUp? SavedFollowUp { get; init; }
        public TaskCompletionSource Connected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Uri? BaseAddress => null;

        public async Task<HttpResponseMessage> SendAsync(Guid companyId, HttpMethod method, string uri, HttpContent? content, CancellationToken ct)
        {
            Assert.Equal(CompanyId, companyId);
            if (method == HttpMethod.Post)
                return new HttpResponseMessage(HttpStatusCode.Accepted)
                {
                    Content = JsonContent.Create(new SharedAgentChatSubmission(ReplyId))
                };

            var readActivity = uri.EndsWith("/activity", StringComparison.Ordinal);
            if (readActivity)
                await ActivityGate.WaitAsync(ct);
            else if (Interlocked.Increment(ref conversationReads) == 1 && HoldFirstConversationRead)
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            var now = DateTimeOffset.UtcNow;
            SharedAgentChatMessage[] messages = IncludeStatusMessages
                ? [new(Guid.NewGuid(), "system", null, null, "A reply could not be generated.", now, null),
                   new(ReplyId, "agent", agent, "Laura", "This action is awaiting approval.", now, null, Guid.NewGuid())]
                : complete || SavedInvoices is not null && !OnlyPublishInvoicesOnCompletion || SavedFollowUp is not null
                    ? [new(ReplyId, "agent", agent, "Laura", SavedFollowUp is null
                        ? "Available cash is SEK 200." : "The reminder draft is awaiting approval.", now, null,
                        SavedApprovalId, OverdueInvoices: SavedInvoices, InvoiceFollowUp: SavedFollowUp)]
                    : [];
            if (HistoricalApprovalId is Guid historicalApprovalId)
                messages = [new(historicalApprovalId, "agent", agent, "Laura", "Invoice 1 approval.", now.AddMinutes(-1), null, historicalApprovalId), .. messages];
            SharedAgentChatActivity[] activity = IncludeStatusMessages
                ? [new("activity", agent, "Work title", "The provider is unavailable.", "blocked", now,
                    $"/agents/{agent:D}?companyId={CompanyId:D}")]
                : [];
            var page = new SharedAgentChatPage([new(agent, AgentName, "Finance Manager", "Finance", null, true)], messages, false, sender);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = readActivity
                    ? JsonContent.Create(activity)
                    : JsonContent.Create(page)
            };
        }

        public Task<HttpResponseMessage> SendStreamingAsync(
            Guid companyId, HttpMethod method, string uri, HttpContent? content, RangeHeaderValue? range, CancellationToken ct)
        {
            Assert.Equal(CompanyId, companyId);
            Assert.Equal(HttpMethod.Get, method);
            Assert.Contains("/agent-chat/answers/", uri, StringComparison.Ordinal);
            if (StreamingUnavailable)
            {
                Connected.TrySetResult();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(pipe.Reader.AsStream()) };
            response.Content.Headers.ContentType = new("text/event-stream");
            Connected.TrySetResult();
            return Task.FromResult(response);
        }

        public Task UpdateAsync(string text, CancellationToken ct) => WriteAsync(new(ReplyId, agent, text), ct);

        public Task ReportProgressAsync(SharedAgentChatProgressPhase phase, CancellationToken ct) =>
            WriteAsync(new(ReplyId, phase == SharedAgentChatProgressPhase.Routing ? null : agent, "") { Progress = phase }, ct);

        public void SaveReply() => complete = true;

        public async Task CompleteAsync(CancellationToken ct)
        {
            SaveReply();
            await WriteAsync(new(ReplyId, null, "", IsComplete: true), ct);
            await pipe.Writer.CompleteAsync();
        }

        private async Task WriteAsync(SharedAgentChatAnswerUpdate update, CancellationToken ct)
        {
            var json = JsonSerializer.Serialize(update, JsonSerializerOptions.Web);
            await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes($"data: {json}\n\n"), ct);
        }
    }
}
