using System.Net;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Infrastructure.Sales;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Api.Tests;

public sealed class MarketingRecordingProcessingTests
{
    [Fact]
    public async Task Resumed_upload_is_durable_and_duplicate_bytes_are_checked_before_queueing()
    {
        using var root = new Sandbox();
        var owner = new RecordingProcessingOwner(Guid.NewGuid(), Guid.NewGuid());
        var request = RenderRequest();
        var store = root.Open();
        var first = await store.CreateAsync(owner, request, default);
        Assert.Equal("uploading", first.State);

        await Put(store, owner, first.Id, "screen", 0, [1, 2]);
        store = root.Open();
        var resumed = await store.CreateAsync(owner, request, default);
        Assert.Equal(2L, resumed.Uploaded.Single(x => x.Id == "screen").Bytes);
        Assert.Equal("incomplete_upload", (await Assert.ThrowsAsync<RecordingProcessingException>(() => store.StartAsync(owner, first.Id, default))).Code);
        Assert.Equal("chunk_offset", (await Assert.ThrowsAsync<RecordingProcessingException>(() => Put(store, owner, first.Id, "screen", 3, [4]))).Code);
        Assert.Equal("chunk_changed", (await Assert.ThrowsAsync<RecordingProcessingException>(() => Put(store, owner, first.Id, "screen", 0, [0, 2, 3]))).Code);

        await Put(store, owner, first.Id, "screen", 1, [2, 3, 4]);
        await Put(store, owner, first.Id, "screen", 0, [1, 2, 3, 4]);
        await Put(store, owner, first.Id, "speech", 0, [5, 6]);
        Assert.Equal("queued", (await store.StartAsync(owner, first.Id, default)).State);
        Assert.Equal("queued", (await root.Open().StartAsync(owner, first.Id, default)).State);
        Assert.Equal("job_changed", (await Assert.ThrowsAsync<RecordingProcessingException>(() => store.CreateAsync(owner,
            request with { Edit = request.Edit! with { Format = "portrait" } }, default))).Code);

        Assert.Equal("cancelled", (await store.CancelAsync(owner, first.Id, default)).State);
        Assert.Empty(Directory.GetFiles(root.Path, "*.media", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Job_identity_is_scoped_to_company_and_user_for_upload_status_cancel_and_video()
    {
        using var root = new Sandbox();
        var store = root.Open();
        var owner = new RecordingProcessingOwner(Guid.NewGuid(), Guid.NewGuid());
        var request = RenderRequest();
        var job = await store.CreateAsync(owner, request, default);
        foreach (var other in new[] { owner with { UserId = Guid.NewGuid() }, owner with { CompanyId = Guid.NewGuid() } })
        {
            Assert.Equal("not_found", (await Assert.ThrowsAsync<RecordingProcessingException>(() => store.GetAsync(other, job.Id, default))).Code);
            Assert.Equal("not_found", (await Assert.ThrowsAsync<RecordingProcessingException>(() => Put(store, other, job.Id, "screen", 0, [2]))).Code);
            Assert.Equal("not_found", (await Assert.ThrowsAsync<RecordingProcessingException>(() => store.CancelAsync(other, job.Id, default))).Code);
            Assert.Equal("not_found", (await Assert.ThrowsAsync<RecordingProcessingException>(() => store.OpenVideoAsync(other, job.Id, default))).Code);
        }
    }

    [Fact]
    public async Task Transcription_accepts_only_the_selected_speech_track_and_render_requires_originals()
    {
        using var root = new Sandbox();
        var store = root.Open();
        var owner = new RecordingProcessingOwner(Guid.NewGuid(), Guid.NewGuid());
        var render = RenderRequest();
        var transcribe = render with { Operation = "transcribe", Edit = null, AudioTrackId = "speech", Language = "sv" };
        Assert.Equal("invalid_request", (await Assert.ThrowsAsync<RecordingProcessingException>(() => store.CreateAsync(owner, transcribe, default))).Code);
        var job = await store.CreateAsync(owner, transcribe with { Uploads = [new("speech", 2)] }, default);
        Assert.Equal("speech", Assert.Single(job.Uploaded).Id);
        Assert.Equal("invalid_chunk", (await Assert.ThrowsAsync<RecordingProcessingException>(() => Put(store, owner, job.Id, "screen", 0, [1]))).Code);
        Assert.Equal("invalid_request", (await Assert.ThrowsAsync<RecordingProcessingException>(() => store.CreateAsync(owner,
            render with { RequestId = Guid.NewGuid(), Uploads = [new("speech", 2)] }, default))).Code);
    }

    [Fact]
    public async Task Route_authenticates_the_company_and_requires_marketing_responsibility()
    {
        using var factory = new TestWebApplicationFactory(new WeeklyWorkspaceFixture.Clock());
        var company = await WeeklyWorkspaceFixture.Seed(factory);
        using var owner = MarketingManagementFixture.Client(factory, company.Company);
        using var foreignCompany = MarketingManagementFixture.Client(factory, company.Foreign);
        using var configuration = await owner.GetAsync("/api/marketing/recording-processing/configuration");
        Assert.Equal(HttpStatusCode.OK, configuration.StatusCode);
        using var rejected = await foreignCompany.GetAsync("/api/marketing/recording-processing/configuration");
        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
    }

    private static Task<RecordingProcessingJob> Put(RecordingProcessingStore store, RecordingProcessingOwner owner,
        Guid id, string track, long offset, byte[] bytes) => store.UploadAsync(owner, id, track, offset, new MemoryStream(bytes), bytes.Length, default);

    private static RecordingProcessingRequest RenderRequest() => new(Guid.NewGuid(), "render",
        new(1, Guid.NewGuid(), "Paws take", "windows", DateTimeOffset.UtcNow, 5000, "completed",
            [new("screen", "screen", "Screen", "screen.mp4", "video/mp4", 0, 5000),
                new("speech", "microphone", "Microphone", "mic.wav", "audio/wav", 0, 5000)], []),
        [new("screen", 4), new("speech", 2)], new("landscape", 0, 5000, [],
            new Dictionary<string, RecordingTrackMix>(), 50, "bottom-right", true, []));

    private sealed class Sandbox : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("vc-record-testing-").FullName;

        internal RecordingProcessingStore Open() => new(Options.Create(new RecordingProcessingOptions
        {
            EnableRendering = true, EnableTranscription = true, StorageRoot = Path,
            FfmpegPath = Environment.ProcessPath, FfprobePath = Environment.ProcessPath, WhisperModelPath = Environment.ProcessPath
        }), new Host { ContentRootPath = Path }, NullLogger<RecordingProcessingStore>.Instance);

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private sealed class Host : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "Record tests";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
