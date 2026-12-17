using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

internal sealed class RecordingProcessingStore(IOptions<RecordingProcessingOptions> config, IHostEnvironment host,
    ILogger<RecordingProcessingStore> log) : IRecordingProcessingService
{
    internal const int ChunkBytes = 4 * 1024 * 1024;
    private const long MaxTrackBytes = 2L * 1024 * 1024 * 1024;
    private const long MaxJobBytes = 4L * 1024 * 1024 * 1024;
    private const string StateFile = "job.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim uploads = new(8, 8);
    private readonly RecordingProcessingOptions options = config.Value;
    private readonly string root = Path.GetFullPath(config.Value.StorageRoot ?? Path.Combine("App_Data", "recording-processing"), host.ContentRootPath);

    internal RecordingProcessingOptions Options => options;
    internal string CatalogLockPath => Path.Combine(root, "catalog.lock");

    public RecordingProcessingConfiguration Configuration() => new(
        options.EnableTranscription && ToolExists(options.FfmpegPath) && ToolExists(options.WhisperModelPath),
        options.EnableRendering && ToolExists(options.FfmpegPath) && ToolExists(options.FfprobePath),
        ChunkBytes, MaxTrackBytes, MaxJobBytes);

    internal bool IsConfigured => options.EnableRendering || options.EnableTranscription;

    private static bool ToolExists(string? path) => path is not null && Path.IsPathFullyQualified(path) && File.Exists(path);

    public async Task<RecordingProcessingJob> CreateAsync(RecordingProcessingOwner owner, RecordingProcessingRequest request, CancellationToken ct)
    {
        var limits = Configuration();
        RecordingProcessingValidation.Validate(request, limits);
        var parent = OwnerFolder(owner);
        var folder = Path.Combine(parent, request.RequestId.ToString("N"));
        Directory.CreateDirectory(root);
        await using var catalog = await LockAsync(CatalogLockPath, ct);
        var saved = await TryReadAsync(folder, ct);
        if (saved is not null)
        {
            if (!JsonSerializer.SerializeToUtf8Bytes(saved.Request, Json).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(request, Json)))
                throw new RecordingProcessingException("job_changed");
            RequireCurrent(saved);
            return ToJob(folder, saved);
        }

        EnsureEnabled(request.Operation);
        var now = DateTimeOffset.UtcNow;
        var requested = request.Uploads.Sum(track => track.Bytes);
        var capacity = Math.Clamp(options.CapacityBytes, MaxJobBytes, 1024L * 1024 * 1024 * 1024);
        var reserved = 0L;
        var jobs = 0;
        var owned = 0;
        foreach (var existingFolder in Folders())
        {
            if (++jobs >= 512) throw new RecordingProcessingException("capacity");
            var job = await TryReadAsync(existingFolder, ct);
            if (job is null) continue;
            if (job.Owner == owner && job.State != "cancelled" && job.ExpiresUtc > now && ++owned >= 8)
                throw new RecordingProcessingException("capacity");
            reserved += ActiveSourceBytes(job) + Length(VideoPath(existingFolder));
            if (reserved > capacity - requested) throw new RecordingProcessingException("capacity");
        }

        Directory.CreateDirectory(folder);
        var state = new RecordingJobState(owner, request, "uploading", now, now.AddHours(12));
        await WriteAsync(folder, state, ct);
        return ToJob(folder, state);
    }

    public async Task<RecordingProcessingJob> GetAsync(RecordingProcessingOwner owner, Guid id, CancellationToken ct)
    {
        var folder = Folder(owner, id);
        var state = await ReadOwnedAsync(folder, owner, ct);
        return ToJob(folder, state);
    }

    public async Task<RecordingProcessingJob> UploadAsync(RecordingProcessingOwner owner, Guid id, string trackId, long offset, Stream body, int length, CancellationToken ct)
    {
        if (!RecordingProcessingValidation.ValidId(trackId) || offset < 0 || length is <= 0 or > ChunkBytes)
            throw new RecordingProcessingException("invalid_chunk");
        var folder = Folder(owner, id);
        var observed = await ReadOwnedAsync(folder, owner, ct);
        if (observed.State != "uploading") throw new RecordingProcessingException("job_changed");
        var track = observed.Request.Uploads.SingleOrDefault(track => track.Id == trackId);
        if (track is null || offset > track.Bytes - length) throw new RecordingProcessingException("invalid_chunk");

        if (!await uploads.WaitAsync(0, ct)) throw new RecordingProcessingException("busy");
        try { return await SaveChunkAsync(owner, folder, trackId, offset, body, length, ct); }
        finally { uploads.Release(); }
    }

    private static async Task<RecordingProcessingJob> SaveChunkAsync(RecordingProcessingOwner owner, string folder,
        string trackId, long offset, Stream body, int length, CancellationToken ct)
    {
        var bytes = GC.AllocateUninitializedArray<byte>(length);
        try { await body.ReadExactlyAsync(bytes, ct); }
        catch (EndOfStreamException) { throw new RecordingProcessingException("invalid_chunk"); }

        await using var stateLock = await LockAsync(LockPath(folder), ct);
        var state = await ReadOwnedAsync(folder, owner, ct);
        if (state.State != "uploading") throw new RecordingProcessingException("job_changed");

        await using (var file = new FileStream(TrackPath(folder, trackId), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            if (offset > file.Length) throw new RecordingProcessingException("chunk_offset");
            var overlap = (int)Math.Min(length, file.Length - offset);
            if (overlap > 0)
            {
                file.Position = offset;
                var existing = GC.AllocateUninitializedArray<byte>(overlap);
                await file.ReadExactlyAsync(existing, ct);
                if (!existing.AsSpan().SequenceEqual(bytes.AsSpan(0, overlap)))
                    throw new RecordingProcessingException("chunk_changed");
            }
            if (overlap < length)
            {
                file.Position = offset + overlap;
                await file.WriteAsync(bytes.AsMemory(overlap), ct);
                await file.FlushAsync(ct);
            }
        }
        return ToJob(folder, state);
    }

    public async Task<RecordingProcessingJob> StartAsync(RecordingProcessingOwner owner, Guid id, CancellationToken ct)
    {
        var folder = Folder(owner, id);
        await using var stateLock = await LockExistingAsync(folder, ct);
        var state = await ReadOwnedAsync(folder, owner, ct);
        if (state.State != "uploading") return ToJob(folder, state);
        EnsureEnabled(state.Request.Operation);
        if (state.Request.Uploads.Any(track => Length(TrackPath(folder, track.Id)) != track.Bytes))
            throw new RecordingProcessingException("incomplete_upload");
        state = state with { State = "queued", ExpiresUtc = DateTimeOffset.UtcNow.AddHours(24) };
        await WriteAsync(folder, state, ct);
        return ToJob(folder, state);
    }

    public async Task<RecordingProcessingJob> CancelAsync(RecordingProcessingOwner owner, Guid id, CancellationToken ct)
    {
        var folder = Folder(owner, id);
        await using var stateLock = await LockExistingAsync(folder, ct);
        var state = await ReadOwnedAsync(folder, owner, ct);
        if (state.State == "cancelled") return ToJob(folder, state);
        var active = state.State == "running";
        state = state with { State = "cancelled", ExpiresUtc = DateTimeOffset.UtcNow.AddHours(1), Transcript = null, ErrorCode = null };
        await WriteAsync(folder, state, ct);
        if (!active) ReleaseFiles(folder, state, keepVideo: false);
        return ToJob(folder, state);
    }

    public async Task<Stream> OpenVideoAsync(RecordingProcessingOwner owner, Guid id, CancellationToken ct)
    {
        var folder = Folder(owner, id);
        await using var stateLock = await LockExistingAsync(folder, ct);
        var state = await ReadOwnedAsync(folder, owner, ct);
        if (state is not { State: "completed", Request.Operation: "render" }) throw new RecordingProcessingException("not_found");
        try
        {
            return new FileStream(VideoPath(folder), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (FileNotFoundException) { throw new RecordingProcessingException("not_found"); }
    }

    private void EnsureEnabled(string operation)
    {
        var limits = Configuration();
        if (operation == "render" ? !limits.RenderingEnabled : !limits.TranscriptionEnabled)
            throw new RecordingProcessingException("unavailable");
    }

    private string OwnerFolder(RecordingProcessingOwner owner)
    {
        if (owner.CompanyId == Guid.Empty || owner.UserId == Guid.Empty) throw new RecordingProcessingException("not_found");
        return Path.Combine(root, owner.CompanyId.ToString("N"), owner.UserId.ToString("N"));
    }

    private string Folder(RecordingProcessingOwner owner, Guid id) => Path.Combine(OwnerFolder(owner), id.ToString("N"));
    internal static string TrackPath(string folder, string id) => Path.Combine(folder, "track-" + id + ".media");
    internal static string VideoPath(string folder) => Path.Combine(folder, "video.mp4");
    internal static string LockPath(string folder) => Path.Combine(folder, "state.lock");
    internal static long Length(string file) { var info = new FileInfo(file); return info.Exists ? info.Length : 0; }

    internal IEnumerable<string> Folders()
    {
        if (!Directory.Exists(root)) yield break;
        foreach (var company in Directory.EnumerateDirectories(root).Where(IsIdFolder))
        foreach (var user in Directory.EnumerateDirectories(company).Where(IsIdFolder))
        foreach (var job in Directory.EnumerateDirectories(user).Where(IsIdFolder)) yield return job;
    }

    private static bool IsIdFolder(string path) => Guid.TryParseExact(Path.GetFileName(path), "N", out _) &&
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    internal static async Task<RecordingJobState?> TryReadAsync(string folder, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(Path.Combine(folder, StateFile), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete);
            return await JsonSerializer.DeserializeAsync<RecordingJobState>(stream, Json, ct);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static async Task WriteAsync(string folder, RecordingJobState state, CancellationToken ct)
    {
        var path = Path.Combine(folder, StateFile);
        var temp = Path.Combine(folder, "job.pending");
        await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(file, state, Json, ct);
            file.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    private static async Task<RecordingJobState> ReadOwnedAsync(string folder, RecordingProcessingOwner owner, CancellationToken ct)
    {
        var state = await TryReadAsync(folder, ct);
        if (state is null || state.Owner != owner) throw new RecordingProcessingException("not_found");
        RequireCurrent(state);
        return state;
    }

    private static void RequireCurrent(RecordingJobState state)
    {
        if (state.ExpiresUtc <= DateTimeOffset.UtcNow) throw new RecordingProcessingException("not_found");
    }

    private static async Task<FileStream> LockExistingAsync(string folder, CancellationToken ct)
    {
        if (!Directory.Exists(folder)) throw new RecordingProcessingException("not_found");
        return await LockAsync(LockPath(folder), ct);
    }

    internal static FileStream? TryLock(string path)
    {
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
    }

    internal static async Task<FileStream> LockAsync(string path, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            if (TryLock(path) is { } handle) return handle;
            await Task.Delay(TimeSpan.FromMilliseconds(75), ct);
        }
        throw new RecordingProcessingException("busy");
    }

    internal void ReleaseFiles(string folder, RecordingJobState state, bool keepVideo)
    {
        foreach (var track in state.Request.Uploads) DeleteFile(TrackPath(folder, track.Id));
        if (!keepVideo) DeleteFile(VideoPath(folder));
    }

    internal void DeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { log.LogWarning("A Record spool file could not be removed ({Type}). Retention will retry.", ex.GetType().Name); }
    }

    private static long ActiveSourceBytes(RecordingJobState state) => state.State is "uploading" or "queued" or "running"
        ? state.Request.Uploads.Sum(track => track.Bytes) : 0;

    private static RecordingProcessingJob ToJob(string folder, RecordingJobState state) => new(
        state.Request.RequestId, state.Request.Manifest.Id, state.Request.Operation, state.State,
        state.Request.Uploads.Select(track => new RecordingUploadTrack(track.Id, state.State == "uploading"
            ? Length(TrackPath(folder, track.Id)) : track.Bytes)).ToArray(),
        state.ExpiresUtc, state.Transcript,
        state is { State: "completed", Request.Operation: "render" } && Length(VideoPath(folder)) > 0, state.ErrorCode);
}

internal sealed record RecordingJobState(RecordingProcessingOwner Owner, RecordingProcessingRequest Request,
    string State, DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc,
    int Attempts = 0, RecordingTranscript? Transcript = null, string? ErrorCode = null);
