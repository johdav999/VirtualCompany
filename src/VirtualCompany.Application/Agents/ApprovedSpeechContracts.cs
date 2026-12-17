namespace VirtualCompany.Application.Agents;

public sealed record ApprovedSpeechProfile(bool Available, string Model, string Voice, string ConfigurationVersion,
    IReadOnlyList<string>? AvailableVoices = null)
{
    public bool SupportsVoice(string voice) => (AvailableVoices ?? [Voice]).Contains(voice, StringComparer.Ordinal);
}
public sealed record ApprovedSpeechRequest(Guid CompanyId, Guid UserId, Guid AgentId, string Text,
    string Language, string Voice, string ConfigurationVersion, string OperationId,
    string Purpose = "approved_sales_narration");
public sealed record ApprovedSpeechResult(byte[] Pcm, string Transcript, string Model, string ProviderResponseId,
    int InputTokens, int OutputTokens, string UsageJson, bool ContentMatches, string? FailureCode = null);

/// <summary>Shared, bounded synthesis of reviewed text. No tools or microphone input.</summary>
public interface IApprovedSpeechGateway
{
    Task<ApprovedSpeechProfile> GetProfileAsync(CancellationToken ct);
    Task<ApprovedSpeechResult> GenerateAsync(ApprovedSpeechRequest request, CancellationToken ct);
}

