using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using VirtualCompany.Shared.Contracts.Chat;
using VirtualCompany.Web.Localization.Formatting;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Components.Agents;

public partial class SharedAgentChatPanel : IAsyncDisposable
{
    [Parameter, EditorRequired] public Guid CompanyId { get; set; }
    [Parameter] public Guid? InitialRecipient { get; set; }
    [Parameter] public bool Visible { get; set; }
    [Parameter] public EventCallback Close { get; set; }
    [Inject] private SharedAgentChatApiClient Api { get; set; } = null!;
    [Inject] private ICompanyPresentationContext Presentation { get; set; } = null!;
    [Inject] private IJSRuntime JS { get; set; } = null!;

    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<Guid, SharedAgentChatMessage> messages = [];
    private readonly Dictionary<Guid, SharedAgentChatMessage> previews = [];
    private readonly Dictionary<Guid, PendingReply> awaitingReplies = [];
    private readonly List<Task> answerStreams = [];
    private IReadOnlyDictionary<Guid, SharedAgentChatParticipant> agents = new Dictionary<Guid, SharedAgentChatParticipant>();
    private IReadOnlyList<SharedAgentChatActivity> activity = [];
    private ElementReference panel;
    private ElementReference scrollport;
    private ElementReference recipientSelect;
    private IJSObjectReference? module;
    private Task? polling;
    private Task? refresh;
    private Task? loadNavigationPreference;
    private NavigationReply? navigationReply;
    private SharedAgentChatMessage? olderCursor;
    private RetryMessage? retry;
    private Guid userId;
    private Guid? selectedRecipient;
    private Guid? appliedHint;
    private string draft = "";
    private bool loaded;
    private bool refreshWhenVisible;
    private bool wasVisible;
    private bool hasOlder;
    private bool loadingOlder;
    private bool sending;
    private bool forbidden;
    private bool readFailed;
    private bool olderFailed;
    private bool activityFailed;
    private bool sendFailed;
    private bool disposed;
    private bool scrollToEnd;
    private bool autoOpenPages = true;
    private bool navigationPreferenceReady;
    private double? previousScrollHeight;

    private IEnumerable<TranscriptEntry> Transcript =>
        messages.Values.Concat(previews.Values.Where(preview => !messages.ContainsKey(preview.Id))).Select(message => new TranscriptEntry(
                $"message-{message.Id:D}", message.CreatedAt, message.SenderType == "agent" ? message.SenderId : null,
                message.SenderName, message.SenderType == "user" && message.SenderId == userId, message, null))
            .Concat(activity.Select(work => new TranscriptEntry($"work-{work.Id}", work.OccurredAt, work.AgentId, null, false, null, work)))
            .OrderBy(entry => entry.OccurredAt).ThenBy(entry => entry.Id, StringComparer.Ordinal);

    private string RecipientValue => selectedRecipient?.ToString("D") ?? "";
    private SharedAgentChatParticipant? Recipient => selectedRecipient is Guid id ? agents.GetValueOrDefault(id) : null;
    private bool AnyRecipients => agents.Values.Any(agent => agent.CanReceive);
    private bool RecipientUnavailable => selectedRecipient.HasValue && Recipient?.CanReceive != true;
    private bool CanSend => AnyRecipients && !RecipientUnavailable && !sending && !string.IsNullOrWhiteSpace(draft);
    private string ComposerPlaceholder => Recipient is { } recipient
        ? Text["ComposeTo", recipient.DisplayName].Value : Text["ComposeAll"].Value;

    protected override void OnInitialized() => Navigation.LocationChanged += OnLocationChanged;

    protected override void OnParametersSet()
    {
        if (InitialRecipient.HasValue && InitialRecipient != appliedHint)
        {
            selectedRecipient = InitialRecipient;
        }

        appliedHint = InitialRecipient;
        refreshWhenVisible |= Visible && !wasVisible;
        wasVisible = Visible;
        if (!Visible)
            navigationReply = null;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        var setup = firstRender ? SetupPanelAsync() : Task.CompletedTask;
        if (firstRender && !disposed)
            polling = PollAsync();

        if (Visible && refreshWhenVisible)
        {
            refreshWhenVisible = false;
            scrollToEnd = true;
            await RefreshAsync();
        }

        await setup;
        if (loaded && !disposed && !navigationPreferenceReady && module is { } browser)
            await (loadNavigationPreference ??= LoadNavigationPreferenceAsync(browser));

        if (Visible && module is not null && (scrollToEnd || previousScrollHeight.HasValue))
        {
            var oldHeight = previousScrollHeight;
            var end = scrollToEnd;
            previousScrollHeight = null;
            scrollToEnd = false;
            try { await module.InvokeVoidAsync("restoreScroll", scrollport, end, oldHeight); }
            catch (Exception exception) when (exception is JSDisconnectedException or JSException) { }
        }
    }

    private async Task SetupPanelAsync()
    {
        try
        {
            module = await JS.InvokeAsync<IJSObjectReference>("import", lifetime.Token, "./js/shared-agent-chat.js?v=20261206");
            await module.InvokeVoidAsync("setupPanel", lifetime.Token, panel);
        }
        catch (Exception exception) when (exception is JSDisconnectedException or JSException or OperationCanceledException) { }
    }

    private async Task PollAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(lifetime.Token))
            {
                await InvokeAsync(RefreshAsync);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private Task RefreshAsync()
    {
        if (disposed || !Visible)
            return Task.CompletedTask;

        return refresh is { IsCompleted: false } ? refresh : refresh = RefreshCoreAsync();
    }

    private async Task RefreshCoreAsync()
    {
        try
        {
            var page = await Api.ReadAsync(CompanyId, null, lifetime.Token);
            if (disposed)
            {
                return;
            }

            var stayAtEnd = !loaded || await IsNearEndAsync();
            readFailed = forbidden = false;
            agents = page.Agents.ToDictionary(agent => agent.Id);
            userId = page.CurrentUserId;
            if (page.HasOlder && messages.Count > 0 && !page.Messages.Any(message => messages.ContainsKey(message.Id)))
            {
                messages.Clear();
                olderCursor = null;
            }
            if (olderCursor is null)
            {
                olderCursor = page.Messages.FirstOrDefault();
                hasOlder = page.HasOlder;
            }

            foreach (var message in page.Messages)
            {
                messages[message.Id] = message;
            }

            foreach (var requestId in awaitingReplies.Where(pair => pair.Value.ReplyId is Guid replyId && messages.ContainsKey(replyId))
                         .Select(pair => pair.Key).ToArray())
            {
                awaitingReplies.Remove(requestId);
            }

            loaded = true;
            scrollToEnd |= stayAtEnd;
            StateHasChanged();
            await OpenReplyPageAsync();
            await RefreshActivityAsync();
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            readFailed = true;
            if (SharedAgentChatApiClient.IsAccessFailure(exception))
            {
                ClearForAccessFailure();
            }
        }
        finally
        {
            if (!disposed)
            {
                StateHasChanged();
            }
        }
    }

    private async Task RefreshActivityAsync()
    {
        try
        {
            activity = await Api.ReadActivityAsync(CompanyId, lifetime.Token);
            activityFailed = false;
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            activityFailed = true;
            if (SharedAgentChatApiClient.IsAccessFailure(exception))
            {
                activity = [];
            }
        }
    }

    private async Task LoadOlderAsync()
    {
        if (!hasOlder || loadingOlder || olderCursor is null)
        {
            return;
        }

        loadingOlder = true;
        olderFailed = false;
        try
        {
            var page = await Api.ReadAsync(CompanyId, olderCursor, lifetime.Token);
            if (disposed)
            {
                return;
            }

            if (module is not null)
            {
                try { previousScrollHeight = await module.InvokeAsync<double>("scrollHeight", scrollport); }
                catch (JSDisconnectedException) { }
            }

            foreach (var message in page.Messages)
            {
                messages[message.Id] = message;
            }

            olderCursor = page.Messages.FirstOrDefault() ?? olderCursor;
            hasOlder = page.HasOlder;
            scrollToEnd = false;
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            olderFailed = true;
            if (SharedAgentChatApiClient.IsAccessFailure(exception))
            {
                ClearForAccessFailure();
            }
        }
        finally
        {
            loadingOlder = false;
        }
    }

    private async Task SendAsync()
    {
        if (!CanSend || disposed)
        {
            return;
        }

        var body = draft.Trim();
        var pending = retry is { } last && last.Body == body && last.Recipient == selectedRecipient
            ? last
            : new RetryMessage(body, selectedRecipient, Guid.NewGuid());
        retry = pending;
        sendFailed = false;
        sending = true;
        awaitingReplies[pending.RequestId] = new(null, IsSending: true);
        navigationReply = new(pending.RequestId, CompanyId, Navigation.Uri);
        scrollToEnd = true;
        var companyId = CompanyId;
        try
        {
            var submission = await Api.SendAsync(companyId, pending.Body, pending.Recipient, pending.RequestId, lifetime.Token);
            if (disposed || companyId != CompanyId)
                return;

            draft = "";
            retry = null;
            awaitingReplies[pending.RequestId] = new(submission?.ReplyId);
            BindNavigationReply(pending.RequestId, submission?.ReplyId);
            answerStreams.RemoveAll(task => task.IsCompleted);
            answerStreams.Add(FollowAnswerAsync(companyId, pending.RequestId));
            scrollToEnd = true;
            await RefreshAsync();
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            awaitingReplies.Remove(pending.RequestId);
            if (navigationReply?.RequestId == pending.RequestId)
                navigationReply = null;
            sendFailed = true;
            if (SharedAgentChatApiClient.IsAccessFailure(exception))
            {
                ClearForAccessFailure();
            }
        }
        finally
        {
            sending = false;
        }
    }

    private async Task FollowAnswerAsync(Guid companyId, Guid requestId)
    {
        Guid? replyId = null;
        var completed = false;
        try
        {
            await foreach (var update in Api.ReadAnswerAsync(companyId, requestId, lifetime.Token))
            {
                if (disposed || companyId != CompanyId || forbidden)
                    return;

                replyId = update.ReplyId;
                BindNavigationReply(requestId, replyId);
                if (update.IsComplete)
                {
                    completed = true;
                    break;
                }

                if (messages.ContainsKey(update.ReplyId))
                {
                    if (awaitingReplies.Remove(requestId))
                        StateHasChanged();
                    continue;
                }

                if (update.Progress is { } phase)
                {
                    if (awaitingReplies.TryGetValue(requestId, out var pending))
                    {
                        awaitingReplies[requestId] = pending with { ReplyId = update.ReplyId, AgentId = update.AgentId, Phase = phase };
                        StateHasChanged();
                    }
                    continue;
                }

                var previous = previews.GetValueOrDefault(update.ReplyId);
                var stayAtEnd = await IsNearEndAsync();
                if (disposed || companyId != CompanyId || forbidden)
                    return;

                previews[update.ReplyId] = new(update.ReplyId, "agent", update.AgentId, null, update.Text,
                    previous?.CreatedAt ?? DateTimeOffset.UtcNow, null);
                awaitingReplies.Remove(requestId);
                scrollToEnd |= stayAtEnd;
                StateHasChanged();
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception exception) when (IsReadFailure(exception) || exception is IOException)
        {
            if (SharedAgentChatApiClient.IsAccessFailure(exception) && !disposed && companyId == CompanyId)
                ClearForAccessFailure();
        }
        finally
        {
            if (!disposed && companyId == CompanyId)
            {
                await RefreshAsync();
                if (completed && replyId is Guid id && !messages.ContainsKey(id) && !forbidden)
                    await RefreshAsync();
                if (replyId.HasValue)
                    previews.Remove(replyId.Value);
                if (completed)
                    awaitingReplies.Remove(requestId);
                else if (awaitingReplies.TryGetValue(requestId, out var pending))
                {
                    if (pending.ReplyId is null)
                        awaitingReplies.Remove(requestId);
                    else
                        awaitingReplies[requestId] = new(pending.ReplyId);
                }
                if (!disposed)
                    StateHasChanged();
            }
        }
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs args) =>
        _ = InvokeAsync(() => { navigationReply = null; });

    private void BindNavigationReply(Guid requestId, Guid? replyId)
    {
        if (replyId.HasValue && navigationReply is { ReplyId: null } pending && pending.RequestId == requestId)
            navigationReply = pending with { ReplyId = replyId };
    }

    private async Task LoadNavigationPreferenceAsync(IJSObjectReference browser)
    {
        try { autoOpenPages = await browser.InvokeAsync<bool>("readAutoOpenPages", lifetime.Token, userId); }
        catch (Exception exception) when (IsBrowserFailure(exception)) { }

        if (!disposed)
        {
            navigationPreferenceReady = true;
            StateHasChanged();
        }
    }

    private async Task SetAutoOpenPagesAsync(ChangeEventArgs args)
    {
        autoOpenPages = args.Value is true;
        if (module is { } browser)
        {
            try { await browser.InvokeVoidAsync("rememberAutoOpenPages", lifetime.Token, userId, autoOpenPages); }
            catch (Exception exception) when (IsBrowserFailure(exception)) { }
        }
    }

    private async Task OpenReplyPageAsync()
    {
        if (navigationReply is not { ReplyId: Guid replyId } pending || !messages.TryGetValue(replyId, out var message))
            return;

        var path = message.SenderType == "agent" ? message switch
        {
            { ApprovalId: Guid approvalId } when approvalId != Guid.Empty => ApprovalPath(message, approvalId),
            { OverdueInvoices: { } invoices } => FinanceRoutes.BuildOverdueReceivablesAgingPath(invoices.AsOfDate, CompanyId),
            _ => null
        } : null;
        if (path is null || module is not { } browser)
        {
            navigationReply = null;
            return;
        }

        await (loadNavigationPreference ??= LoadNavigationPreferenceAsync(browser));
        var tabVisible = autoOpenPages && navigationReply == pending && await IsNavigationTabVisibleAsync(browser);
        if (navigationReply != pending)
            return;

        navigationReply = null;
        if (!tabVisible || !autoOpenPages || disposed || forbidden || !Visible ||
            CompanyId != pending.CompanyId || Navigation.Uri != pending.Origin)
            return;

        if (Navigation.ToAbsoluteUri(path).AbsoluteUri != Navigation.Uri)
            Navigation.NavigateTo(path);
    }

    private string ApprovalPath(SharedAgentChatMessage message, Guid approvalId) =>
        message.PostingApprovalBillId is Guid billId && billId != Guid.Empty
            ? FinanceRoutes.BuildBillPostingApprovalPath(billId, CompanyId, approvalId)
            : $"/approvals?companyId={CompanyId:D}&approvalId={approvalId:D}";

    private async Task<bool> IsNavigationTabVisibleAsync(IJSObjectReference browser)
    {
        try { return await browser.InvokeAsync<bool>("isVisiblePage", lifetime.Token); }
        catch (Exception exception) when (IsBrowserFailure(exception)) { return false; }
    }

    private static bool IsBrowserFailure(Exception exception) =>
        exception is JSDisconnectedException or JSException or OperationCanceledException;

    private string DescribeProgress(PendingReply pending)
    {
        var participant = pending.AgentId is Guid id ? agents.GetValueOrDefault(id) : null;
        var name = participant?.DisplayName ?? Text["AnAgent"].Value;
        return pending.Phase switch
        {
            SharedAgentChatProgressPhase.Routing => Text["RoutingReply"].Value,
            SharedAgentChatProgressPhase.ReviewingRequest => Text["AgentReviewingRequest", name].Value,
            SharedAgentChatProgressPhase.CheckingRecords => Text["AgentCheckingRecords", name].Value,
            SharedAgentChatProgressPhase.PreparingAction => Text["AgentPreparingAction", name].Value,
            SharedAgentChatProgressPhase.PreparingReply => Text["AgentPreparingReply", name].Value,
            _ => Text[pending.IsSending ? "Sending" : "WaitingForReply"].Value
        };
    }

    private void SelectRecipient(ChangeEventArgs args) =>
        selectedRecipient = Guid.TryParse(args.Value?.ToString(), out var id) ? id : null;

    private async Task FocusRecipientAsync()
    {
        try { await recipientSelect.FocusAsync(); }
        catch (JSDisconnectedException) { }
    }

    private Task HandleKeyAsync(KeyboardEventArgs args) =>
        args.Key == "Escape" ? Close.InvokeAsync() : Task.CompletedTask;

    private async Task<bool> IsNearEndAsync()
    {
        if (module is null)
        {
            return false;
        }
        try { return await module.InvokeAsync<bool>("isNearEnd", scrollport); }
        catch (Exception exception) when (exception is JSDisconnectedException or JSException or OperationCanceledException) { return false; }
    }

    private string ActivityStatus(SharedAgentChatActivity work)
    {
        if (work.Status == "recommended" && work.Id.StartsWith("run:", StringComparison.Ordinal))
            return Text["Activity_run_ready_for_review"].Value;

        var label = Text[$"Activity_{work.Status}"];
        return label.ResourceNotFound ? Text["Activity_other"].Value : label.Value;
    }

    private string ActivityLinkText(string localRoute)
    {
        const string agents = "/agents/";
        var path = new Uri("https://local.test" + localRoute).AbsolutePath;
        if (path.StartsWith(agents, StringComparison.OrdinalIgnoreCase) && Guid.TryParse(path.AsSpan(agents.Length), out _))
            return Text["OpenAgentProfile"].Value;
        if (path == "/finance/workbench")
            return Text["OpenFinanceWorkspace"].Value;

        return Text["OpenWork"].Value;
    }

    private DateTimeOffset InCompanyZone(DateTimeOffset value)
    {
        if (Presentation.TimeZoneId is not { } zone
            || !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var timeZone))
        {
            return value;
        }
        return TimeZoneInfo.ConvertTime(value, timeZone);
    }

    private static bool IsReadFailure(Exception exception) =>
        exception is HttpRequestException or JsonException or OperationCanceledException;

    private void ClearForAccessFailure()
    {
        forbidden = true;
        loaded = false;
        hasOlder = false;
        olderFailed = false;
        olderCursor = null;
        messages.Clear();
        previews.Clear();
        awaitingReplies.Clear();
        navigationReply = null;
        activity = [];
        agents = new Dictionary<Guid, SharedAgentChatParticipant>();
        draft = "";
        retry = null;
    }

    public async ValueTask DisposeAsync()
    {
        disposed = true;
        Navigation.LocationChanged -= OnLocationChanged;
        await lifetime.CancelAsync();
        if (polling is not null)
        {
            await polling;
        }
        await Task.WhenAll(answerStreams);
        if (module is not null)
        {
            try { await module.DisposeAsync(); }
            catch (JSDisconnectedException) { }
        }
        lifetime.Dispose();
    }

    private sealed record PendingReply(Guid? ReplyId, Guid? AgentId = null, SharedAgentChatProgressPhase? Phase = null, bool IsSending = false);
    private sealed record NavigationReply(Guid RequestId, Guid CompanyId, string Origin, Guid? ReplyId = null);

    private sealed record TranscriptEntry(string Id, DateTimeOffset OccurredAt, Guid? AgentId, string? SenderName,
        bool IsOwn, SharedAgentChatMessage? Message, SharedAgentChatActivity? Work)
    {
        public bool IsSystem => Message?.SenderType == "system";
    }
    private sealed record RetryMessage(string Body, Guid? Recipient, Guid RequestId);
}
