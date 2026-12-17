namespace VirtualCompany.Infrastructure.Sales;

public sealed class RecordingProcessingOptions
{
    public const string Section = "MarketingRecordingProcessing";

    public bool EnableRendering { get; set; }
    public bool EnableTranscription { get; set; }
    public string? StorageRoot { get; set; }
    public string? FfmpegPath { get; set; }
    public string? FfprobePath { get; set; }
    public string? WhisperModelPath { get; set; }
    public long CapacityBytes { get; set; } = 32L * 1024 * 1024 * 1024;
    public int RetentionHours { get; set; } = 24;
}
