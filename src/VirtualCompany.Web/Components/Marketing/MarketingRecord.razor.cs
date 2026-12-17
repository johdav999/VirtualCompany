using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using VirtualCompany.Shared.Contracts.Marketing;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Components.Marketing;

public partial class MarketingRecord
{
    private static readonly JsonSerializerOptions StreamJson = new(JsonSerializerDefaults.Web);
    private static readonly (string Value, string Label)[] CameraPositions =
    [
        ("bottom-right", "BottomRight"), ("bottom-left", "BottomLeft"),
        ("top-right", "TopRight"), ("top-left", "TopLeft"), ("hidden", "Hidden")
    ];

    [Parameter, EditorRequired] public Guid CompanyId { get; set; }
    [Parameter, EditorRequired] public Guid UserId { get; set; }
    [Parameter] public Guid? AgentId { get; set; }
    [Parameter] public bool CanManage { get; set; }
    [Parameter] public string? TimeZoneId { get; set; }
    [Inject] private MarketingApiClient Api { get; set; } = null!;

    private readonly CancellationTokenSource lifetime = new();
    private ElementReference workspace;
    private DotNetObjectReference<MarketingRecord>? reference;
    private IJSObjectReference? module;
    private IJSObjectReference? editor;
    private WorkspaceState state = new();
    private bool disposed;
    private int extraSegments;
    private string? takeTitle;
    private string brief = "";
    private int targetDuration = 30;
    private string targetFormat = "portrait";
    private bool wantNarration = true;
    private string? transcript;
    private Guid? transcriptLoadedId;
    private bool transcriptionConsent;
    private bool renderConsent;
    private bool replaceCaptions;
    private bool analysisConsent;
    private bool narrationEnabled;
    private bool narrationConsent;
    private bool agentBusy;
    private string? agentError;
    private MarketingRecordingPlan? plan;
    private MarketingRecordingCut? cut;
    private Guid? cutId;
    private string narrationScript = "";

    private DraftState Draft => state.Draft ?? new();
    private bool Ready => state.Phase == "Ready";
    private bool CaptureReady => Ready && !state.Capturing && !state.Voiceover && !agentBusy;
    private bool EditorReady => CaptureReady && state.HasPlayback;
    private bool ServerReady => CaptureReady && state.SelectedId.HasValue;
    private List<TrackState> SpeechTracks => state.Tracks.Where(track => track.Kind is "microphone" or "voiceover" or "appAudio")
        .OrderBy(track => track.Kind == "microphone" ? 0 : track.Kind == "voiceover" ? 1 : 2).ToList();
    private bool AnalysisLengthSupported => state.DurationMs is >= 500 and <= 14_400_000;
    private long CutDuration => Draft.Cuts.Count == 0 ? Draft.OutMs - Draft.InMs :
        Draft.Cuts.Sum(value => Math.Max(0, Math.Min(Draft.OutMs, value.EndMs) - Math.Max(Draft.InMs, value.StartMs)));
    private string RecorderUri => "virtualcompany-recorder:record" +
        (takeTitle is null ? "" : "?title=" + Uri.EscapeDataString(takeTitle));

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;
        try
        {
            module = await JS.InvokeAsync<IJSObjectReference>("import", lifetime.Token, "./js/marketing-record.js");
            reference = DotNetObjectReference.Create(this);
            editor = await module.InvokeAsync<IJSObjectReference>("mountRecordWorkspace", lifetime.Token, workspace, reference,
                $"{CompanyId:D}/{UserId:D}", new
                {
                    defaultTitle = RecordText["DefaultTitle"].Value,
                    screen = RecordText["Screen"].Value,
                    webcam = RecordText["Webcam"].Value,
                    microphone = RecordText["Microphone"].Value,
                    appAudio = RecordText["AppAudio"].Value,
                    voiceover = RecordText["Voiceover"].Value,
                    pairingInvalid = RecordText["WindowsInvalidCode"].Value
                }, CanManage);
        }
        catch (JSDisconnectedException) { return; }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
        catch (JSException)
        {
            state = new WorkspaceState { Phase = "Unavailable", Issue = "StorageUnavailable" };
            await InvokeAsync(StateHasChanged);
            return;
        }

        if (CanManage && AgentId is Guid agent)
        {
            try
            {
                var config = await Api.GetRecordingNarrationConfigurationAsync(CompanyId, agent, lifetime.Token);
                narrationEnabled = config.Enabled;
                await InvokeAsync(StateHasChanged);
            }
            catch (MarketingApiException)
            {
                // Source recording and the local editor remain available when the provider is disabled.
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
            }
        }
    }

    [JSInvokable]
    public Task RecordChanged(WorkspaceState update) => InvokeAsync(() =>
    {
        if (disposed || update.UpdateNumber <= state.UpdateNumber) return;
        if (update.SelectedId != state.SelectedId)
        {
            extraSegments = 0;
            cut = null;
            cutId = null;
            transcript = null;
            transcriptLoadedId = null;
            transcriptionConsent = renderConsent = replaceCaptions = false;
            narrationScript = "";
            analysisConsent = narrationConsent = false;
        }
        if (update.SelectedId != state.SelectedId && update.SavedTranscript is { } saved)
            transcript = saved;
        if (update.Processing?.Transcribe is { State: "completed", Transcript.Length: > 0, Id: Guid jobId } transcription &&
            transcriptLoadedId != jobId)
        {
            transcriptLoadedId = jobId;
            if (string.IsNullOrWhiteSpace(transcript)) transcript = transcription.Transcript;
        }
        if (update.Processing?.Transcribe?.Id != state.Processing?.Transcribe?.Id) transcriptionConsent = false;
        if (update.Processing?.Render?.Id != state.Processing?.Render?.Id) renderConsent = false;
        if (update.Note == "TranscriptCaptionsAdded") replaceCaptions = false;
        if (update.SegmentsChanged != state.SegmentsChanged) extraSegments = 0;
        state = update;
        StateHasChanged();
    });

    [JSInvokable]
    public async Task RecordChangedStream(IJSStreamReference reference)
    {
        await using var disposableReference = reference;
        await using var stream = await reference.OpenReadStreamAsync(512 * 1024, lifetime.Token);
        var update = await JsonSerializer.DeserializeAsync<WorkspaceState>(stream, StreamJson, lifetime.Token);
        if (update is not null) await RecordChanged(update);
    }

    private bool ValidateBrief()
    {
        if (!string.IsNullOrWhiteSpace(brief) && targetDuration is >= 5 and <= 180) return true;
        agentError = "AgentInvalidBrief";
        return false;
    }

    private Task CreatePlanAsync()
    {
        if (!ValidateBrief()) return Task.CompletedTask;
        return ExecuteAgentAsync(async agent =>
        {
            plan = await Api.PlanRecordingAsync(CompanyId, agent,
                new MarketingRecordingPlanRequest(brief.Trim(), targetDuration, targetFormat, wantNarration), lifetime.Token);
            var title = brief.Trim().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0];
            takeTitle = title[..Math.Min(title.Length, 120)];
        });
    }

    private static bool MayStart(ProcessingJobState? job) => job is null ||
        (!job.Busy && (job.Id is null || job.State is "cancelled" or "expired"));

    private Task SuggestCutAsync()
    {
        if (editor is null || state.SelectedId is not Guid recording || !analysisConsent || !AnalysisLengthSupported || !ValidateBrief())
            return Task.CompletedTask;
        var takeDuration = state.DurationMs;
        return ExecuteAgentAsync(async agent =>
        {
            await using var payload = await editor.InvokeAsync<IJSStreamReference>("analysisFrames", lifetime.Token, recording);
            await using var stream = await payload.OpenReadStreamAsync(1024 * 1024, lifetime.Token);
            var samples = await JsonSerializer.DeserializeAsync<RecordedEvidence>(stream, StreamJson, lifetime.Token);
            if (samples is null) throw new JSException("Record preview is unavailable.");
            cut = await Api.RecommendRecordingCutAsync(CompanyId, agent,
                new MarketingRecordingCutRequest(recording, brief.Trim(), takeDuration, targetDuration, targetFormat,
                    samples.Markers, samples.Transcript, samples.Frames), lifetime.Token);
            cutId = recording;
            narrationScript = cut.NarrationScript ?? "";
            narrationConsent = false;
        });
    }

    private Task ApplyCutAsync()
    {
        if (editor is null || cut is null || cutId is not Guid recording) return Task.CompletedTask;
        return ExecuteAgentAsync(async _ => await editor.InvokeVoidAsync("applyCut", lifetime.Token, recording, cut));
    }

    private Task GenerateNarrationAsync()
    {
        if (editor is null || cutId is not Guid recording || !narrationEnabled || !narrationConsent ||
            string.IsNullOrWhiteSpace(narrationScript) || narrationScript.Length > 650) return Task.CompletedTask;
        return ExecuteAgentAsync(async agent =>
        {
            var bytes = await Api.GenerateRecordingNarrationAsync(CompanyId, agent,
                new MarketingRecordingNarrationRequest(recording, narrationScript.Trim(), true), lifetime.Token);
            using var stream = new DotNetStreamReference(new MemoryStream(bytes, writable: false));
            await editor.InvokeVoidAsync("addNarration", lifetime.Token, recording, stream);
            narrationConsent = false;
        });
    }

    private async Task ExecuteAgentAsync(Func<Guid, Task> action)
    {
        if (AgentId is not Guid agent || agentBusy) return;
        agentBusy = true;
        agentError = null;
        try { await action(agent); }
        catch (JSDisconnectedException) { }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (JSException) { agentError = "AnalysisMediaFailed"; }
        catch (MarketingApiException) { agentError = "AgentFailed"; }
        finally { agentBusy = false; }
    }

    private string MarkerTitle(MarketingRecordingMarker marker) => string.IsNullOrWhiteSpace(marker.Label)
        ? RecordText["MarkerTime", Time(marker.AtMs)]
        : $"{marker.Label} · {Time(marker.AtMs)}";

    private string Mode(string value) => RecordText[value switch
    {
        "windows" => "WindowsMode", "monitor" => "MonitorMode", "obs" => "ObsMode", _ => "BrowserMode"
    }];

    private string TrackName(string kind) => RecordText[kind switch
    {
        "webcam" => "Webcam", "appAudio" => "AppAudio", "microphone" => "Microphone",
        "music" => "Music", "voiceover" => "Voiceover", _ => "Screen"
    }];

    private IEnumerable<CutState> TrackPlacements(TrackState track)
    {
        if (track.TimeBase != "cut")
        {
            var start = track.OffsetMs + track.DelayMs;
            var end = Math.Clamp(start + track.DurationMs, 0, state.DurationMs);
            start = Math.Clamp(start, 0, state.DurationMs);
            if (end > start) yield return new(start, end);
            yield break;
        }

        var cuts = Draft.Cuts.Count > 0 ? Draft.Cuts : [new(Draft.InMs, Draft.OutMs)];
        var outputMs = 0L;
        foreach (var cut in cuts)
        {
            var sourceStart = Math.Max(Draft.InMs, cut.StartMs);
            var length = Math.Min(Draft.OutMs, cut.EndMs) - sourceStart;
            if (length <= 0) continue;
            var start = Math.Max(outputMs, track.DelayMs);
            var end = Math.Min(outputMs + length, track.DelayMs + track.DurationMs);
            if (end > start) yield return new(sourceStart + start - outputMs, sourceStart + end - outputMs);
            outputMs += length;
        }
    }

    private string TrackPosition(CutState placement) => $"left:{Percent(placement.StartMs)}%;width:{Percent(placement.EndMs - placement.StartMs)}%";

    private string Percent(long position) => (state.DurationMs > 0
        ? Math.Clamp(position * 100d / state.DurationMs, 0, 100) : 0).ToString("0.###", CultureInfo.InvariantCulture);

    private string Created(DateTimeOffset utc)
    {
        if (TimeZoneId is null) return utc.ToString("g", CultureInfo.CurrentCulture);
        try
        {
            return TimeZoneInfo.ConvertTimeBySystemTimeZoneId(utc, TimeZoneId).ToString("g", CultureInfo.CurrentCulture);
        }
        catch (TimeZoneNotFoundException) { return utc.ToString("g", CultureInfo.CurrentCulture); }
        catch (InvalidTimeZoneException) { return utc.ToString("g", CultureInfo.CurrentCulture); }
    }

    private static string Time(long milliseconds) => TimeSpan.FromMilliseconds(Math.Max(0, milliseconds))
        .ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
    private static string Seconds(long milliseconds) => (milliseconds / 1000d).ToString("0.###", CultureInfo.InvariantCulture);
    private static int Gain(double? amplitude) => (int)Math.Round((amplitude ?? 1) * 100);

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        await lifetime.CancelAsync();
        try
        {
            if (editor is not null)
            {
                await editor.InvokeVoidAsync("dispose");
                await editor.DisposeAsync();
            }
            if (module is not null) await module.DisposeAsync();
        }
        catch (JSDisconnectedException) { }
        finally
        {
            reference?.Dispose();
            lifetime.Dispose();
        }
    }

    public sealed class WorkspaceState
    {
        public string Phase { get; init; } = "Loading";
        public int UpdateNumber { get; init; }
        public string? Issue { get; init; }
        public string? Note { get; init; }
        public bool Capturing { get; init; }
        public bool BrowserPreviewUnavailable { get; init; }
        public bool WindowsLive { get; init; }
        public bool WindowsPreviewConnected { get; init; }
        public string? WindowsPreviewStatus { get; init; }
        public long ElapsedMs { get; init; }
        public int MarkerCount { get; init; }
        public bool NoAudio { get; init; }
        public bool Voiceover { get; init; }
        public bool Playing { get; init; }
        public bool HasPlayback { get; init; }
        public bool Rendered { get; init; }
        public int Progress { get; init; }
        public IReadOnlyList<TakeState> Projects { get; init; } = [];
        public bool MoreProjects { get; init; }
        public bool ShowingOlder { get; init; }
        public int SegmentsChanged { get; init; }
        public int Revision { get; init; }
        public Guid? SelectedId { get; init; }
        public long DurationMs { get; init; }
        public IReadOnlyList<TrackState> Tracks { get; init; } = [];
        public IReadOnlyList<MarketingRecordingMarker> Markers { get; init; } = [];
        public DraftState? Draft { get; init; }
        public ProcessingState? Processing { get; init; }
        public string? SavedTranscript { get; init; }
    }

    public sealed record TakeState(Guid Id, string Title, DateTimeOffset StartedUtc, long DurationMs, string State, string CaptureMode,
        string? CreatedLocal);
    public sealed record TrackState(string Id, string Kind, string Name, long OffsetMs, long DurationMs,
        long DelayMs = 0, bool Muted = false, double? Gain = null, string? TimeBase = null);
    public sealed record CutState(long StartMs, long EndMs);
    public sealed record CaptionState(long StartMs, long EndMs, string Text);
    public sealed record ProcessingState(bool TranscriptionEnabled, bool RenderingEnabled, string? ConfigurationError,
        ProcessingJobState? Transcribe, ProcessingJobState? Render);
    public sealed record ProcessingJobState(Guid? Id, string State, string? Issue, bool Busy, long Total, long Uploaded,
        string? SourceId, string? Transcript, int CaptionCount, string? VideoUrl, int? FrozenRevision);
    public sealed class DraftState
    {
        public string Format { get; init; } = "landscape";
        public long InMs { get; init; }
        public long OutMs { get; init; }
        public int CropX { get; init; } = 50;
        public string Webcam { get; init; } = "bottom-right";
        public bool Duck { get; init; } = true;
        public IReadOnlyList<CutState> Cuts { get; init; } = [];
        public IReadOnlyList<CaptionState> Captions { get; init; } = [];
    }

    private sealed record RecordedEvidence(IReadOnlyList<MarketingRecordingFrame> Frames, IReadOnlyList<MarketingRecordingMarker> Markers,
        string? Transcript);
}
