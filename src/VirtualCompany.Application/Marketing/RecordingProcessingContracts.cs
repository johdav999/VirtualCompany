using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Application.Marketing;

public readonly record struct RecordingProcessingOwner(Guid CompanyId, Guid UserId);

public interface IRecordingProcessingService
{
    RecordingProcessingConfiguration Configuration();
    Task<RecordingProcessingJob> CreateAsync(RecordingProcessingOwner owner, RecordingProcessingRequest request, CancellationToken ct);
    Task<RecordingProcessingJob> GetAsync(RecordingProcessingOwner owner, Guid id, CancellationToken ct);
    Task<RecordingProcessingJob> UploadAsync(RecordingProcessingOwner owner, Guid id, string trackId, long offset, Stream body, int length, CancellationToken ct);
    Task<RecordingProcessingJob> StartAsync(RecordingProcessingOwner owner, Guid id, CancellationToken ct);
    Task<RecordingProcessingJob> CancelAsync(RecordingProcessingOwner owner, Guid id, CancellationToken ct);
    Task<Stream> OpenVideoAsync(RecordingProcessingOwner owner, Guid id, CancellationToken ct);
}

public sealed class RecordingProcessingException(string code) : Exception(code)
{
    public string Code { get; } = code;
}
