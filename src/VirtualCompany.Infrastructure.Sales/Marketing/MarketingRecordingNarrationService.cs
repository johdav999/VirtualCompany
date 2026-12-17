using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

public sealed class MarketingRecordingNarrationOptions
{
    public const string SectionName = "MarketingRecordingNarration";
    public bool Enabled { get; set; }
}

public sealed class MarketingRecordingNarrationService(IMarketingAgentAccessGuard access,
    IApprovedSpeechGateway speech, IAuditEventWriter audit, IOptions<MarketingRecordingNarrationOptions> options,
    VirtualCompanyDbContext db, ILogger<MarketingRecordingNarrationService> logger) : IMarketingRecordingNarrationService
{
    private const int MaxPcmBytes = 2_880_000;
    private const string Purpose = "approved_marketing_recording_narration";

    public async Task<MarketingRecordingNarrationConfiguration> GetConfigurationAsync(Guid companyId, Guid agentId,
        CancellationToken ct)
    {
        await access.RequireActiveMarketingAgentAsync(companyId, agentId, ct);
        return new(options.Value.Enabled && (await speech.GetProfileAsync(ct)).Available);
    }

    public async Task<byte[]> GenerateAsync(Guid companyId, Guid agentId, Guid actorUserId,
        MarketingRecordingNarrationRequest request, CancellationToken ct)
    {
        await access.RequireActiveMarketingAgentAsync(companyId, agentId, ct);
        if (actorUserId == Guid.Empty || request.RecordingId == Guid.Empty || !request.ReviewedAndAcceptsProviderUse ||
            string.IsNullOrWhiteSpace(request.Script) || request.Script.Length > 650 ||
            request.Language is not (null or "en" or "sv" or "fr" or "es"))
            throw new MarketingRecordingAdviceException(MarketingRecordingAdviceException.NarrationReviewRequired);
        if (!options.Value.Enabled)
            throw new MarketingRecordingAdviceException(MarketingRecordingAdviceException.NarrationUnavailable);

        var profile = await speech.GetProfileAsync(ct);
        if (!profile.Available)
            throw new MarketingRecordingAdviceException(MarketingRecordingAdviceException.NarrationUnavailable);

        var locale = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        var language = request.Language ?? (locale is "sv" or "es" or "fr" ? locale : "en");
        var attemptId = Guid.NewGuid().ToString("N");
        var auditContext = new AuditEventWriteRequest(companyId, "user", actorUserId, "marketing_recording_narration",
            "marketing_recording", request.RecordingId.ToString("N"), "requested", CorrelationId: attemptId,
            Metadata: new Dictionary<string, string?> { ["agentId"] = agentId.ToString("N"), ["language"] = language });
        await WriteAuditAsync(auditContext, ct);

        ApprovedSpeechResult result;
        try
        {
            result = await speech.GenerateAsync(new(companyId, actorUserId, agentId, request.Script.Trim(),
                language, profile.Voice, profile.ConfigurationVersion, attemptId, Purpose), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await WriteFailedAttemptAsync(auditContext, "cancelled");
            throw;
        }
        catch (Exception error) when (error is RealtimeAgentUnavailableException or OperationCanceledException or
            InvalidOperationException or HttpRequestException or System.Net.WebSockets.WebSocketException or System.Text.Json.JsonException)
        {
            logger.LogWarning("Recording narration attempt {AttemptId} ended with {ExceptionType}.", attemptId, error.GetType().Name);
            await WriteFailedAttemptAsync(auditContext, "outcome_unknown");
            throw new MarketingRecordingAdviceException(MarketingRecordingAdviceException.NarrationOutcomeUnknown);
        }

        var usable = result.ContentMatches && result.Model == profile.Model &&
            result.Pcm.Length is >= 2 and <= MaxPcmBytes && result.Pcm.Length % 2 == 0;
        var receipt = new Dictionary<string, string?>(auditContext.Metadata!)
        {
            ["inputTokens"] = result.InputTokens.ToString(CultureInfo.InvariantCulture),
            ["outputTokens"] = result.OutputTokens.ToString(CultureInfo.InvariantCulture),
            ["durationMilliseconds"] = (result.Pcm.Length / 48).ToString(CultureInfo.InvariantCulture)
        };
        await WriteAuditAsync(auditContext with { Outcome = usable ? "completed" : "rejected", Metadata = receipt }, ct);
        if (!usable)
            throw new MarketingRecordingAdviceException(MarketingRecordingAdviceException.NarrationUnusable);
        return SalesNarrationService.Wave(result.Pcm);
    }

    private async Task WriteFailedAttemptAsync(AuditEventWriteRequest context, string outcome)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await WriteAuditAsync(context with { Outcome = outcome }, timeout.Token); }
        catch (Exception error)
        {
            logger.LogWarning("Recording narration attempt {AttemptId} could not record its final state ({ExceptionType}).",
                context.CorrelationId, error.GetType().Name);
        }
    }

    private async Task WriteAuditAsync(AuditEventWriteRequest request, CancellationToken ct)
    {
        await audit.WriteAsync(request, ct);
        await db.SaveChangesAsync(ct);
    }
}
