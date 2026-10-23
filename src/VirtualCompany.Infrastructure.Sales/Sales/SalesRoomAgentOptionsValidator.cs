using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace VirtualCompany.Infrastructure.Sales;

internal sealed class SalesRoomAgentOptionsValidator(
    IHostEnvironment environment, TimeProvider clock, ILogger<SalesRoomAgentOptionsValidator> logger)
    : IValidateOptions<SalesRoomAgentOptions>
{
    public ValidateOptionsResult Validate(string? name, SalesRoomAgentOptions options)
    {
        var bounded = options.LeaseSeconds is >= 15 and <= 120 && options.RenewalSeconds is >= 5 and <= 60 &&
            options.RenewalSeconds < options.LeaseSeconds && options.PreRollMilliseconds is >= 200 and <= 300 &&
            options.TrailingSilenceMilliseconds is >= 500 and <= 800 && options.MinimumSpeechMilliseconds is >= 40 and <= 300 &&
            options.MaximumUtteranceSeconds is >= 5 and <= 60 && options.MaximumInputAudioSeconds is >= 60 and <= 7200 &&
            options.MaximumOutputAudioSeconds is >= 60 and <= 7200 && options.MaximumSessionMinutes is >= 1 and <= 120 &&
            options.PlaybackStopAcknowledgementTimeoutMilliseconds is >= 100 and <= 5000 &&
            options.OrganizerDisconnectGraceSeconds is >= 0 and <= 60 &&
            options.ReconciliationIntervalSeconds is >= 2 and <= 60 && options.DialogueConfigurationProblem is null;
        if (!bounded)
            return ValidateOptionsResult.Fail("SalesRoomAgent timing/audio limits or dialogue configuration are outside supported safety boundaries.");

        var now = clock.GetUtcNow().UtcDateTime;
        var problem = SalesRoomOperationsPolicy.ConfigurationProblem(options, now);
        if (problem is null) return ValidateOptionsResult.Success;

        var detail = problem == "provider_rates_stale"
            ? $"SalesRoomAgent:ProviderRateCheckedUtc={options.ProviderRateCheckedUtc:O}; ProviderRateMaximumAgeDays={options.ProviderRateMaximumAgeDays}. Verify the provider pricing before refreshing its evidence."
            : "Check the SalesRoomAgent concurrency and provider-cost configuration.";
        var expiredEvidence = options.ProviderRateMaximumAgeDays is >= 1 and <= 90 &&
            options.ProviderRateCheckedUtc.Kind != DateTimeKind.Unspecified &&
            options.ProviderRateCheckedUtc.ToUniversalTime() < now.AddDays(-options.ProviderRateMaximumAgeDays);
        if (problem == "provider_rates_stale" && expiredEvidence && environment.IsDevelopment())
        {
            // This only isolates local host startup. Admission and the worker still
            // enforce ConfigurationProblem, so no AI session can use stale pricing.
            logger.LogWarning("Browser-room AI is blocked by {Reason}. Development API startup will continue. {Detail}", problem, detail);
            return ValidateOptionsResult.Success;
        }

        return ValidateOptionsResult.Fail($"SalesRoomAgent configuration rejected: {problem}. {detail}");
    }
}
