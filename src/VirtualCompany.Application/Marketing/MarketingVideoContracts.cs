using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Application.Marketing;

public interface IMarketingVideoService
{
    MarketingVideoConfiguration Configuration();
    Task DeleteAsync(Guid companyId, Guid userId, Guid id, CancellationToken ct);
    Task<IReadOnlyList<MarketingNarrationVoice>> VoicesAsync(string provider, CancellationToken ct);
    Task<IReadOnlyList<MarketingVideoDto>> ListAsync(Guid companyId, Guid briefId, CancellationToken ct);
    Task<MarketingVideoDto> CreateAsync(Guid companyId, Guid userId, Guid briefId, CreateMarketingVideoRequest request, CancellationToken ct);
    Task<MarketingVideoDto?> CancelAsync(Guid companyId, Guid id, CancellationToken ct);
    Task<MarketingVideoDto> ReviseAsync(Guid companyId, Guid userId, Guid id, ReviseMarketingVideoRequest request, CancellationToken ct);
    Task<MarketingVideoApprovalReview> ReviewAsync(Guid companyId, Guid userId, Guid id, ReviewMarketingVideoRequest request, CancellationToken ct);
    Task<MarketingVideoDto> ApproveAsync(Guid companyId, Guid id, ApproveMarketingVideoRequest request, CancellationToken ct);
    Task<Stream?> OpenVideoAsync(Guid companyId, Guid id, CancellationToken ct);
}

// Internal normalized production contract; provider JSON stays in the adapter.
public interface IVideoProductionClient
{
    Task<IReadOnlyList<MarketingNarrationVoice>> VoicesAsync(string provider, CancellationToken ct) => throw new VideoProductionException("voices_unavailable", "Voice selection is unavailable. Check the local studio.");
    Task<VideoProductionStatus> SubmitAsync(string inputJson, string idempotencyKey, CancellationToken ct);
    Task<VideoProductionStatus> GetAsync(Guid jobId, CancellationToken ct);
    Task CancelAsync(Guid jobId, CancellationToken ct);
    Task<byte[]> DownloadAsync(Guid jobId, CancellationToken ct);
    Task<VideoProductionThumbnail> DownloadThumbnailAsync(Guid jobId, CancellationToken ct) => throw new VideoProductionException("thumbnail_unavailable", "The production client does not provide thumbnails.");
}
public sealed record VideoProductionStatus(Guid JobId, string State, int Progress, string? FailureCode,
    string? Sha256, bool TechnicalQaPassed, string QaJson, string? FailureSummary = null);
public sealed class VideoProductionException(string code, string message, bool transient = false) : Exception(message)
{
    public string Code { get; } = code;
    public bool Transient { get; } = transient;
}
