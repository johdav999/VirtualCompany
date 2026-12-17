using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using VirtualCompany.Shared.Contracts.Marketing;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Components.Marketing;

public partial class MarketingMultitrack
{
    [Parameter, EditorRequired] public Guid CompanyId { get; set; }
    [Parameter, EditorRequired] public Guid AgentId { get; set; }
    [Parameter, EditorRequired] public Guid UserId { get; set; }
    [Parameter] public bool CanManage { get; set; }

    private static readonly string[] ClipColumns = ["Asset","SourceStart","Position","ClipDuration","Layer","Gain","Active","Actions"];
    private static readonly string[] Languages = ["en","sv","fr","es"];
    private readonly CancellationTokenSource lifetime = new();
    private readonly HashSet<string> selected = [], required = [];
    private readonly Dictionary<Guid, string> names = [];
    private readonly Dictionary<string, Guid> pending = [];
    private Task? polling;
    private List<MultitrackEdit> clips = [];
    private List<CaptureSession> sessions = [];
    private List<CaptureMedia> library = [];
    private CaptureCapabilities? capabilities;
    private CaptureSession? session;
    private Guid? sessionCursor, libraryCursor;
    private CaptureManifest? manifest;
    private CaptureRenderJob? job;
    private CreativeReview? review;
    private bool watched, busy, narrationAvailable, voiceConsent, musicConsent;
    private string? error;
    private string format = "landscape", brief = "", script = "", musicPrompt = "";
    private string narrationLanguage = Languages.Contains(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName)
        ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : "en";
    private int maximum = 600, visibleClips = 40, visibleIssues = 25, targetSeconds = 30;
    private int captureHeight=1080, captureFps=60;
    private decimal duration;
    private MarketingRecordingPlan? plan;
    private MarketingRecordingCut? cut;
    private MarketingRenderCritique? critique;
    private string? critiqueIdentity, consentedCritique;
    private string callToAction="";
    private string CritiqueIdentity => JsonSerializer.Serialize(new {JobId=job?.Id,Sha256=job?.Result?.Sha256,Brief=brief.Trim(),CTA=callToAction.Trim(),narrationLanguage});
    private bool CritiqueConsent
    {
        get => consentedCritique == CritiqueIdentity;
        set => consentedCritique = value ? CritiqueIdentity : null;
    }
    private byte[]? pendingVoice;
    private string? pendingScript;
    private string JobStorage => $"vc.capture.job.v1.{CompanyId:D}.{AgentId:D}.{UserId:D}";
    private string VideoUrl => $"/marketing/capture/{CompanyId:D}/{AgentId:D}/{job!.Id:D}/video";
    private bool ActiveSession => sessions.Any(s => s.State is "created" or "starting" or "recording" or "stopping");
    private bool HasManifest => session?.State is "completed" or "failed" or "interrupted" or "cancelled";
    private bool JobRunning => job is {State: not ("succeeded" or "failed" or "cancelled")};
    private int CanvasWidth => format == "portrait" ? 1080 : 1920;
    private int CanvasHeight => format == "portrait" ? 1920 : 1080;
    private bool CanStart => CanManage && !busy && (session?.State == "created" ||
        (!ActiveSession && capabilities?.Available == true && selected.Count is > 0 and <= 16 && maximum is >= 1 and <= 3600));
    private bool ValidTimeline => duration is >= 0.016667m and <= 3600 && clips.Any(c => c.Active) &&
        clips.Count(c => c.Active) <= 8192 && clips.Where(c => c.Active).All(c => c.Valid && c.FitsCanvas(CanvasWidth,CanvasHeight) && c.PositionSeconds + c.DurationSeconds <= duration);
    private bool ValidBrief => !string.IsNullOrWhiteSpace(brief) && brief.Length <= 2000 && targetSeconds is >= 5 and <= 180;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;
        await RunAsync(async () =>
        {
            await LoadWorkspace();
            var stored = await JS.InvokeAsync<string?>("sessionStorage.getItem", lifetime.Token, JobStorage);
            if (Guid.TryParse(stored, out var saved))
            {
                job = await Read<CaptureRenderJob>("job", saved);
                await LoadReview();
            }
        });
        if (!lifetime.IsCancellationRequested)
        {
            polling = PollAsync();
            StateHasChanged();
        }
    }

    private async Task PollAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(lifetime.Token))
            {
                await InvokeAsync(async () =>
                {
                    if (busy || (session?.State is not ("starting" or "recording" or "stopping") && !JobRunning)) return;
                    await RunAsync(async () =>
                    {
                        if (session?.State is "starting" or "recording" or "stopping")
                        {
                            SetSession(await Read<CaptureSession>("session", session.Id));
                            if (HasManifest)
                            {
                                await LoadLibraryPage(null);
                                if (clips.Count == 0) await LoadManifest();
                            }
                        }
                        if (JobRunning) { job = await Read<CaptureRenderJob>("job", job!.Id); await LoadReview(); }
                    });
                    StateHasChanged();
                });
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private Task RefreshAsync() => RunAsync(async () =>
    {
        await LoadWorkspace();
        if (job is not null) { job = await Read<CaptureRenderJob>("job", job.Id); await LoadReview(); }
    });

    private async Task LoadWorkspace()
    {
        capabilities = await Read<CaptureCapabilities>("capabilities");
        selected.RemoveWhere(id => !capabilities.Sources.Any(s => s.SourceId == id));
        await LoadSessionPage(null);
        var existing = sessions.FirstOrDefault(s => s.Id == session?.Id);
        SetSession(existing ?? sessions.FirstOrDefault(s => s.State is "starting" or "recording" or "stopping" or "created") ?? sessions.FirstOrDefault());
        await LoadLibraryPage(null);
        if (CanManage)
        {
            try { narrationAvailable = (await Api.GetRecordingNarrationConfigurationAsync(CompanyId, AgentId, lifetime.Token)).Enabled; }
            catch (MarketingApiException) { narrationAvailable = false; }
        }
    }

    private Task MoreSessions() => sessionCursor is Guid cursor ? RunAsync(() => LoadSessionPage(cursor)) : Task.CompletedTask;
    private Task MoreAssets() => libraryCursor is Guid cursor ? RunAsync(() => LoadLibraryPage(cursor)) : Task.CompletedTask;

    private async Task LoadSessionPage(Guid? cursor)
    {
        var page = await Read<CaptureSessionList>("sessions",cursor);
        var connectsToLoaded = page.Sessions.Count > 0 && sessions.Any(s => s.Id == page.Sessions[^1].Id);
        if (cursor.HasValue || !connectsToLoaded) sessionCursor = page.NextCursor;
        sessions = cursor.HasValue
            ? sessions.Concat(page.Sessions).DistinctBy(s => s.Id).ToList()
            : page.Sessions.Concat(sessions).DistinctBy(s => s.Id).ToList();
    }

    private async Task LoadLibraryPage(Guid? cursor)
    {
        var page = await Read<CaptureLibrary>("library",cursor);
        var connectsToLoaded = page.Assets.Count > 0 && library.Any(a => a.AssetId == page.Assets[^1].AssetId);
        if (cursor.HasValue || !connectsToLoaded) libraryCursor = page.NextCursor;
        library = cursor.HasValue
            ? library.Concat(page.Assets).DistinctBy(a => a.AssetId).ToList()
            : page.Assets.Concat(library).DistinctBy(a => a.AssetId).ToList();
    }

    private void SetSession(CaptureSession? value)
    {
        if (value?.Id != session?.Id) { manifest = null; cut = null; script = ""; pendingVoice = null; voiceConsent = false; }
        session = value;
        if (value is null) return;
        int index = sessions.FindIndex(s => s.Id == value.Id);
        if (index >= 0) sessions[index] = value; else sessions.Insert(0, value);
    }

    private void ChangeSession(ChangeEventArgs args)
    {
        if (Guid.TryParse(args.Value?.ToString(), out var id)) SetSession(sessions.FirstOrDefault(s => s.Id == id));
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (busy || lifetime.IsCancellationRequested) return;
        busy = true;
        error = null;
        try { await action(); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (OperationCanceledException) { error = "Retry"; }
        catch (HttpRequestException e) { error = e.StatusCode switch
        { HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => "Forbidden", HttpStatusCode.Conflict => "Conflict",
          HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway => "Connect", _ => "Retry" }; }
        catch (MarketingApiException) { error = "RequestFailed"; }
        catch (IOException) { error = "Transfer"; }
        catch (JSException) { error = "BrowserStorage"; }
        catch (JsonException) { error = "RequestFailed"; }
        finally { busy = false; }
    }

    private Task<TValue> Read<TValue>(string operation, Guid? id = null) =>
        Api.ReadCaptureAsync<TValue>(CompanyId, AgentId, operation, id, lifetime.Token);

    private Task<TValue> Write<TValue>(string operation, string identity, HttpContent? body = null, Guid? target = null)
    {
        var key = StableId($"{CompanyId:D}/{AgentId:D}/{UserId:D}/{operation}/{target:D}/{identity}");
        return Api.WriteCaptureAsync<TValue>(CompanyId, AgentId, operation, key, target, body, lifetime.Token);
    }

    private static Guid StableId(string value) => new(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 16));
    private void ToggleSource(CaptureSource source)
    {
        if (!selected.Add(source.SourceId)) selected.Remove(source.SourceId);
        else if (source.Role != "microphone") required.Add(source.SourceId);
    }
    private void ToggleRequired(CaptureSource source) { if (!required.Add(source.SourceId)) required.Remove(source.SourceId); }

    private Task StartAsync()
    {
        if (!CanStart) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            if (session?.State != "created")
            {
                var tracks = capabilities!.Sources.Where(s => selected.Contains(s.SourceId)).OrderBy(s => s.SourceId, StringComparer.Ordinal)
                    .Select(s => new CaptureTrack(StableId(s.SourceId), s.Role, s.SourceId, required.Contains(s.SourceId))).ToArray();
                var configuration = new CaptureConfiguration(1,captureFps,captureHeight==720 ? 1280 : 1920,captureHeight,maximum,tracks);
                using var content = JsonContent.Create(configuration);
                var identity = JsonSerializer.Serialize(configuration);
                if (!pending.TryGetValue(identity, out var attempt)) pending[identity] = attempt = Guid.NewGuid();
                SetSession(await Write<CaptureSession>("create",attempt.ToString("D"),content));
                pending.Remove(identity);
            }
            SetSession(await Write<CaptureSession>("start","",target:session!.Id));
        });
    }

    private Task ChangeStateAsync(string action) => !CanManage || session is null ? Task.CompletedTask :
        RunAsync(async () => SetSession(await Write<CaptureSession>(action,"",target:session.Id)));

    private Task OpenManifestAsync() => RunAsync(LoadManifest);
    private async Task LoadManifest()
    {
        if (!HasManifest) return;
        manifest = await Read<CaptureManifest>("manifest", session!.Id);
        clips = BuildClips(null);
        duration = manifest.DurationUs / 1_000_000m;
        visibleIssues = 25;
        visibleClips = 40;
    }
    private List<MultitrackEdit> BuildClips(IReadOnlyList<MarketingRecordingSegment>? selections) =>
        MultitrackEdit.FromManifest(manifest!, selections,(t,s) => $"{Role(t.Role)} · {Short(s.AssetId)}");

    private void Add(CaptureMedia asset, bool fit = false)
    {
        if (!CanManage) return;
        var length = asset.DurationUs / 1_000_000m;
        if (fit && duration > 0) length = Math.Min(duration,length);
        clips.Add(new() {Asset=asset,Label=AssetLabel(asset),DurationSeconds=length,Layer=Math.Min(255,clips.Select(c=>c.Layer).DefaultIfEmpty(-1).Max()+1)});
        duration = Math.Max(duration,length);
    }

    private void SetTrackActive(int track,ChangeEventArgs args)
    {
        if (!CanManage || args.Value is not bool active) return;
        foreach (var clip in clips.Where(c=>c.RecordedTrack==track)) clip.Active=active;
    }

    private void MoveTrack(int track,ChangeEventArgs args)
    {
        var members=clips.Where(c=>c.RecordedTrack==track).ToArray();
        if (!CanManage || members.Length==0) return;
        if (!decimal.TryParse(args.Value?.ToString(),NumberStyles.Float,CultureInfo.InvariantCulture,out var start) ||
            start is < 0 or > 3600 || members.Any(c=>!c.Valid)) { error="InvalidTimeline"; return; }
        var shift=start-members.Min(c=>c.PositionSeconds);
        var end=members.Max(c=>c.PositionSeconds+c.DurationSeconds)+shift;
        if (end>3600) { error="InvalidTimeline"; return; }
        foreach (var clip in members) clip.PositionSeconds+=shift;
        duration=Math.Max(duration,end);
        error=null;
    }

    private static string? TrackGain(MultitrackEdit[] members) => members.All(c=>c.GainDb==members[0].GainDb)
        ? members[0].GainDb.ToString(CultureInfo.InvariantCulture) : null;
    private void SetTrackGain(int track,ChangeEventArgs args)
    {
        if (!CanManage || !double.TryParse(args.Value?.ToString(),NumberStyles.Float,CultureInfo.InvariantCulture,out var gain) ||
            !double.IsFinite(gain) || gain is < -96 or > 24) return;
        foreach (var clip in clips.Where(c=>c.RecordedTrack==track)) clip.GainDb=gain;
    }

    private Task ImportAsync(InputFileChangeEventArgs args)
    {
        if (!CanManage) return Task.CompletedTask;
        var file = args.File;
        if (file.Size is <= 0 or > 268_435_456) { error = "ImportSize"; return Task.CompletedTask; }
        return RunAsync(async () =>
        {
            // Hash the upload in a streaming pass. A retry of different bytes with
            // the same browser filename cannot reuse the previous import key.
            await using var scan = file.OpenReadStream(268_435_456,lifetime.Token);
            var name = Path.GetFileName(file.Name);
            var identity = Convert.ToHexString(await SHA256.HashDataAsync(scan,lifetime.Token)) + "/" + name;
            await using var source = file.OpenReadStream(268_435_456,lifetime.Token);
            using var body = new StreamContent(source);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            body.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileNameStar=name };
            body.Headers.ContentLength = file.Size;
            Remember(await Write<CaptureMedia>("import",identity,body),file.Name);
        });
    }

    private void Remember(CaptureMedia asset, string label)
    {
        names[asset.AssetId] = label;
        library.RemoveAll(a => a.AssetId == asset.AssetId);
        library.Insert(0,asset);
    }
    private string AssetLabel(CaptureMedia asset) => names.GetValueOrDefault(asset.AssetId) ?? asset.DisplayName ?? $"{Role(asset.Kind)} · {Short(asset.AssetId)}";
    private string Role(string? role) => T[role switch
    { "gameplay" or "screen" or "window" or "display" => "Screen", "app-audio" => "AppAudio", "microphone" => "Mic", "audio" => "Audio", _ => "Video" }];
    private string State(string value) => T["State_" + value];
    private static string IssueLabel(string code) => code.ToLowerInvariant() switch
    {
        "source_approval_missing" => "SourceApprovalMissing",
        "source_capture_failed" or "source_unavailable" => "SourceFailed",
        "insufficient_capture_storage" => "StorageLow",
        "window_minimized" => "Minimized",
        "window_resized" => "Resized",
        "audio_timestamp_unavailable" => "AudioClock",
        "audio_discontinuity" => "AudioGap",
        _ => "CaptureDeviation"
    };
    private static string Short(Guid id) => id.ToString("N")[..8];
    private static string Seconds(long us) => (us/1_000_000m).ToString("0.###",CultureInfo.CurrentCulture) + " s";

    private Task RenderAsync()
    {
        if (!CanManage || !ValidTimeline || JobRunning) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var timeline = new MediaTimeline(2,"media-timeline",(long)decimal.Round(duration*1_000_000m),CanvasWidth,CanvasHeight,
                60,clips.Where(c=>c.Active).Select(c=>c.Clip()).ToList());
            using var body = JsonContent.Create(timeline);
            job = await Write<CaptureRenderJob>("render",JsonSerializer.Serialize(timeline),body);
            watched = false; review = null;
            await JS.InvokeVoidAsync("sessionStorage.setItem",lifetime.Token,JobStorage,job.Id.ToString("D"));
            await LoadReview();
        });
    }

    private async Task LoadReview()
    {
        if (job?.Result is {TechnicalQaPassed:true,Sha256:not null})
            review = await Read<CreativeReview>("review",job.Id);
    }

    private Task RetryRenderAsync() => !CanManage || job?.State is not ("failed" or "cancelled") ? Task.CompletedTask :
        RunAsync(async () =>
        {
            var identity = $"retry/{job.Id:D}";
            if (!pending.TryGetValue(identity,out var attempt)) pending[identity]=attempt=Guid.NewGuid();
            job = await Write<CaptureRenderJob>("retry",attempt.ToString("D"),target:job.Id);
            pending.Remove(identity);
            review=null;
            watched=false;
            await LoadReview();
        });

    private Task ReviewAsync(bool approved) => !CanManage || !watched || job?.Result?.Sha256 is not string hash ? Task.CompletedTask :
        RunAsync(async () =>
        {
            using var body = JsonContent.Create(new {sha256=hash,approved});
            review = await Write<CreativeReview>("review",$"{hash}/{review?.Key}/{approved}",body,job.Id);
            watched = false;
        });

    private Task CritiqueAsync()
    {
        if (!CanManage || !CritiqueConsent || job?.Result is not {TechnicalQaPassed:true,Sha256:string hash} ||
            string.IsNullOrWhiteSpace(brief) || brief.Length>2000 || callToAction.Length>240) return Task.CompletedTask;
        var id=job.Id;
        var identity=CritiqueIdentity;
        return RunAsync(async () =>
        {
            var answer=await Api.CritiqueRenderAsync(CompanyId,AgentId,
                new(id,hash,brief.Trim(),string.IsNullOrWhiteSpace(callToAction) ? null : callToAction.Trim(),narrationLanguage,true),
                lifetime.Token);
            if (answer.JobId!=id || !string.Equals(answer.Sha256,hash,StringComparison.OrdinalIgnoreCase))
            {
                error="DifferentVersion";
                return;
            }
            critique=answer;
            critiqueIdentity=identity;
            consentedCritique=null;
        });
    }

    private Task PlanAsync() => !CanManage || !ValidBrief ? Task.CompletedTask : RunAsync(async () =>
        plan = await Api.PlanRecordingAsync(CompanyId,AgentId,new(brief.Trim(),targetSeconds,format,true),lifetime.Token));

    private Task AnalyzeAsync() => !CanManage || !ValidBrief || !HasManifest ? Task.CompletedTask : RunAsync(async () =>
    {
        manifest = await Read<CaptureManifest>("manifest",session!.Id);
        var candidates = manifest.Tracks.Where(t => t.Kind == "video").SelectMany(t => t.Segments).OrderBy(s => s.StartUs).ToArray();
        if (candidates.Length == 0) { error = "NoFrames"; return; }
        List<MarketingRecordingFrame> frames = [];
        var count = Math.Min(6,candidates.Length);
        for (var i = 0; i < count; i++)
        {
            var segment = candidates[count == 1 ? 0 : (int)((long)i * (candidates.Length-1)/(count-1))];
            var preview = await Read<FramePreview>("preview",segment.AssetId);
            if (preview.SourceTimeUs < segment.SourceInUs || preview.SourceTimeUs >= segment.SourceInUs+segment.DurationUs) continue;
            frames.Add(new((segment.StartUs+preview.SourceTimeUs-segment.SourceInUs)/1000,preview.JpegBase64));
        }
        if (frames.Count == 0) { error = "NoFrames"; return; }
        cut = await Api.RecommendRecordingCutAsync(CompanyId,AgentId,
            new(session.Id,brief.Trim(),manifest.DurationUs/1000,targetSeconds,format,[],Frames:frames,NarrationLanguage:narrationLanguage),lifetime.Token);
        script = cut.NarrationScript;
        ResetVoiceConsent();
    });

    private void ApplyCut()
    {
        if (!CanManage || cut is null || manifest is null) return;
        clips = BuildClips(cut.Segments);
        duration = cut.Segments.Sum(s => s.EndMs-s.StartMs) / 1000m;
        format = cut.Format;
        visibleClips = 40;
    }

    private void ResetVoiceConsent() { voiceConsent=false; pendingVoice=null; pendingScript=null; }
    private void ResetMusicConsent() => musicConsent=false;
    private Task VoiceAsync() => !CanManage || !voiceConsent || !narrationAvailable || manifest is null ||
        string.IsNullOrWhiteSpace(script) || script.Length > 650 ? Task.CompletedTask : RunAsync(async () =>
        {
            var identity = $"{manifest.SessionId:D}/{narrationLanguage}/{script.Trim()}";
            if (pendingVoice is null || pendingScript != identity)
            {
                pendingVoice = await Api.GenerateRecordingNarrationAsync(CompanyId,AgentId,new(manifest.SessionId,script.Trim(),true,narrationLanguage),lifetime.Token);
                pendingScript = identity;
            }
            using var body = new ByteArrayContent(pendingVoice);
            body.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            body.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileNameStar=T["VoiceTrack"]+".wav" };
            var asset = await Write<CaptureMedia>("import",Convert.ToHexString(SHA256.HashData(pendingVoice)),body);
            Remember(asset,T["VoiceTrack"]); Add(asset,true); ResetVoiceConsent();
        });
    private Task MusicAsync() => !CanManage || !musicConsent || string.IsNullOrWhiteSpace(musicPrompt) || targetSeconds is < 5 or > 180 ?
        Task.CompletedTask : RunAsync(async () =>
        {
            var request = new {prompt=musicPrompt.Trim(),durationMs=targetSeconds*1000,approved=true};
            using var body = JsonContent.Create(request);
            var asset = await Write<CaptureMedia>("music",JsonSerializer.Serialize(request),body);
            Remember(asset,T["MusicTrack"]); Add(asset,true);
            clips[^1].GainDb=-18;
            musicConsent=false;
        });

    private sealed record FramePreview(string JpegBase64, long SourceTimeUs);
    private sealed record CreativeReview(Guid JobId,string Sha256,bool? Approved,string? Key=null);

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync();
        if (polling is not null) await polling;
        lifetime.Dispose();
    }
}

