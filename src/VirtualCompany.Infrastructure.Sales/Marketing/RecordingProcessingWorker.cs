using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

internal sealed class RecordingProcessingWorker(RecordingProcessingStore store, IServiceScopeFactory scopes,
    ILogger<RecordingProcessingWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!store.IsConfigured) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await SweepAsync(stoppingToken); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or RecordingProcessingException)
            { log.LogWarning("Record job sweep will retry ({FailureType}).", error.GetType().Name); }
        }
    }

    internal async Task SweepAsync(CancellationToken ct)
    {
        var candidates = new List<(string Folder, DateTimeOffset Created)>();
        foreach (var folder in store.Folders())
        {
            ct.ThrowIfCancellationRequested();
            var state = await RecordingProcessingStore.TryReadAsync(folder, ct);
            if (state is null)
            {
                // A restart between creating the folder and publishing its first metadata can leave an orphan.
                if (Directory.GetCreationTimeUtc(folder) < DateTime.UtcNow.AddHours(-1)) await ExpireAsync(folder, ct);
                continue;
            }
            if (state.ExpiresUtc <= DateTimeOffset.UtcNow) { await ExpireAsync(folder, ct); continue; }
            if (state.State is "queued" or "running") candidates.Add((folder, state.CreatedUtc));
            if (state.State is "cancelled" or "completed" or "failed" && state.Request.Uploads.Any(track => File.Exists(RecordingProcessingStore.TrackPath(folder, track.Id))))
                await CleanTerminalSourcesAsync(folder, ct);
        }
        foreach (var candidate in candidates.OrderBy(job => job.Created))
        {
            await using var jobLock = RecordingProcessingStore.TryLock(Path.Combine(candidate.Folder, "worker.lock"));
            if (jobLock is null) continue;
            var job = await ClaimAsync(candidate.Folder, ct);
            if (job is null) continue;
            await RunAsync(candidate.Folder, job, ct);
            break;
        }
    }

    private async Task<RecordingJobState?> ClaimAsync(string folder, CancellationToken ct)
    {
        await using var stateLock = await RecordingProcessingStore.LockAsync(RecordingProcessingStore.LockPath(folder), ct);
        var state = await RecordingProcessingStore.TryReadAsync(folder, ct);
        if (state is null || state.State is not ("queued" or "running") || state.ExpiresUtc <= DateTimeOffset.UtcNow) return null;
        if (state.Attempts >= 2)
        {
            state = state with { State = "failed", ErrorCode = "interrupted", ExpiresUtc = Expiration() };
            await RecordingProcessingStore.WriteAsync(folder, state, ct);
            store.ReleaseFiles(folder, state, keepVideo: false);
            return null;
        }
        state = state with { State = "running", Attempts = state.Attempts + 1, ExpiresUtc = DateTimeOffset.UtcNow.AddHours(24) };
        await RecordingProcessingStore.WriteAsync(folder, state, ct);
        return state;
    }

    private async Task RunAsync(string folder, RecordingJobState job, CancellationToken hostToken)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        operation.CancelAfter(TimeSpan.FromHours(2));
        var cancellation = WatchCancellationAsync(folder, operation);
        RecordingTranscript? transcript = null;
        string? failure = null;
        var output = Path.Combine(folder, "output.pending.mp4");
        try
        {
            var settings = store.Configuration();
            var request = job.Request;
            if (request.Operation == "transcribe" && settings.TranscriptionEnabled)
            {
                var track = request.Manifest.Tracks.Single(track => track.Id == request.AudioTrackId);
                transcript = await RecordingTranscriber.TranscribeAsync(store.Options.FfmpegPath!, store.Options.WhisperModelPath!,
                    RecordingProcessingStore.TrackPath(folder, track.Id), track, request.Language!, operation.Token);
            }
            else if (request.Operation == "render" && settings.RenderingEnabled)
            {
                store.DeleteFile(output);
                await RecordingMediaRenderer.RenderAsync(store.Options.FfmpegPath!, store.Options.FfprobePath!, request,
                    request.Uploads.ToDictionary(track => track.Id, track => RecordingProcessingStore.TrackPath(folder, track.Id)), output, operation.Token);
                if (RecordingProcessingStore.Length(output) is <= 0 or > 4L * 1024 * 1024 * 1024) failure = "output_invalid";
            }
            else failure = "unavailable";
        }
        catch (OperationCanceledException) when (hostToken.IsCancellationRequested) { return; }
        catch (OperationCanceledException) { failure = "processing_timeout"; }
        catch (InvalidDataException) { failure = "media_invalid"; }
        catch (Exception error)
        {
            failure = "processing_failed";
            log.LogWarning("Record job {JobId} failed ({FailureType}).", job.Request.RequestId, error.GetType().Name);
        }
        finally
        {
            await operation.CancelAsync();
            await cancellation;
        }

        await using (var stateLock = await RecordingProcessingStore.LockAsync(RecordingProcessingStore.LockPath(folder), hostToken))
        {
            var current = await RecordingProcessingStore.TryReadAsync(folder, hostToken);
            if (current is null) return;
            if (current.State != "cancelled")
            {
                if (failure is null && job.Request.Operation == "render") File.Move(output, RecordingProcessingStore.VideoPath(folder), overwrite: true);
                current = current with { State = failure is null ? "completed" : "failed", ErrorCode = failure,
                    Transcript = failure is null ? transcript : null, ExpiresUtc = Expiration() };
                await RecordingProcessingStore.WriteAsync(folder, current, hostToken);
            }
            store.ReleaseFiles(folder, current, keepVideo: current.State == "completed" && job.Request.Operation == "render");
            store.DeleteFile(output);
            job = current;
        }
        await AuditAsync(job, hostToken);
    }

    private static async Task WatchCancellationAsync(string folder, CancellationTokenSource operation)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(operation.Token))
                if ((await RecordingProcessingStore.TryReadAsync(folder, operation.Token))?.State == "cancelled")
                {
                    await operation.CancelAsync();
                    break;
                }
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
    }

    private async Task AuditAsync(RecordingJobState job, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IAuditEventWriter>().WriteAsync(new AuditEventWriteRequest(
                job.Owner.CompanyId, "user", job.Owner.UserId, "marketing_recording_" + job.Request.Operation,
                "marketing_recording", job.Request.Manifest.Id.ToString("N"), job.State,
                CorrelationId: job.Request.RequestId.ToString("N")), ct);
            await scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>().SaveChangesAsync(ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        { log.LogWarning("Record job {JobId} could not record an audit receipt ({FailureType}).", job.Request.RequestId, error.GetType().Name); }
    }

    private DateTimeOffset Expiration() => DateTimeOffset.UtcNow.AddHours(Math.Clamp(store.Options.RetentionHours, 1, 168));

    private async Task CleanTerminalSourcesAsync(string folder, CancellationToken ct)
    {
        await using var worker = RecordingProcessingStore.TryLock(Path.Combine(folder, "worker.lock"));
        if (worker is null) return;
        await using var stateLock = RecordingProcessingStore.TryLock(RecordingProcessingStore.LockPath(folder));
        if (stateLock is null) return;
        var current = await RecordingProcessingStore.TryReadAsync(folder, ct);
        if (current?.State is "cancelled" or "completed" or "failed")
        {
            store.ReleaseFiles(folder, current, keepVideo: current.State == "completed" && current.Request.Operation == "render");
            store.DeleteFile(Path.Combine(folder, "output.pending.mp4"));
        }
    }

    private async Task ExpireAsync(string folder, CancellationToken ct)
    {
        try
        {
            await using var catalog = RecordingProcessingStore.TryLock(store.CatalogLockPath);
            if (catalog is null) return;
            // Once expired callers can no longer acquire the job, and an active worker keeps its lease open.
            using (var worker = RecordingProcessingStore.TryLock(Path.Combine(folder, "worker.lock")))
            using (var state = RecordingProcessingStore.TryLock(RecordingProcessingStore.LockPath(folder)))
            {
                if (worker is null || state is null) return;
                var current = await RecordingProcessingStore.TryReadAsync(folder, ct);
                if (current is not null && current.ExpiresUtc > DateTimeOffset.UtcNow) return;
                File.Delete(Path.Combine(folder, "job.json"));
            }
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { log.LogWarning("Record retention will retry removal ({FailureType}).", error.GetType().Name); }
    }
}
