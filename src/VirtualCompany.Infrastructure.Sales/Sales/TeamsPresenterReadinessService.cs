using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;
using VirtualCompany.Application.Sales;

using VirtualCompany.Infrastructure.Sales.Sales;

namespace VirtualCompany.Infrastructure.Sales;

internal sealed class TeamsPresenterReadinessService(
    IOptions<TeamsPresenterOptions> configured,
    ITeamsPresenterPackageBuilder packageBuilder,
    ITeamsTenantRegistrationService registrations,
    TimeProvider timeProvider,
    IHostEnvironment environment,
    ILogger<TeamsPresenterReadinessService> logger,
    ITeamsPresenterRolloutPolicy rolloutPolicy,
    ITeamsMeetingMediaAdapter? teamsMedia = null,
    ITeamsMediaHostRuntime? mediaHost = null) : ITeamsPresenterReadinessService
{
    private static readonly Meter Meter = new("VirtualCompany.Sales.TeamsPresenter", "2.0.0");
    private static readonly Counter<long> Evaluations = Meter.CreateCounter<long>("sales.teams_presenter.readiness.evaluations");
    private static readonly Counter<long> StateChanges = Meter.CreateCounter<long>("sales.teams_presenter.readiness.state_changes");
    private static string? lastFingerprint;

    public async Task<TeamsPresenterReadinessDto> GetReadinessAsync(Guid? companyId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var options = configured.Value;
        var configurationIssues = TeamsPresenterConfigurationEvaluator.Evaluate(options);
        var packageIssues = packageBuilder.Validate();
        var packageReady = packageIssues.Count == 0;
        var credentialMode = TeamsPresenterConfigurationEvaluator.ResolveCredentialMode(options);
        var credentialConfigured = credentialMode is "managed_identity" or "workload_identity" ||
                                   credentialMode == "certificate" && IsConfiguredReference(options.CertificateReference) ||
                                   credentialMode == "client_secret" && IsConfiguredReference(options.ClientSecretReference);
        if (credentialMode == "client_secret" && !environment.IsDevelopment() && !environment.IsEnvironment("Testing"))
        {
            credentialConfigured = false;
        }
        var requestsCalling = options.CallControlEnabled || options.AudioEnabled || options.VisualMediaEnabled;
        var approvedRoute = options.MediaRouteApproved &&
                            options.MediaRoute is "teams_application_hosted" or "certified_provider";
        var registration = companyId.HasValue
            ? await registrations.GetAsync(companyId.Value, cancellationToken)
            : null;
        var rollout = companyId.HasValue
            ? await rolloutPolicy.EvaluateAsync(companyId.Value, null, registration?.EntraTenantId, cancellationToken)
            : null;
        var consentReady = registration?.ConsentStatus == TeamsTenantVerificationStates.Verified;
        var permissionsReady = registration?.PermissionStatus == TeamsTenantVerificationStates.Verified;
        var policyReady = registration?.PolicyStatus == TeamsTenantVerificationStates.Attested;
        var callbackReady = registration?.Status == TeamsTenantRegistrationStates.Ready;
        var callControlReady = options.Enabled && options.CallControlEnabled && callbackReady &&
                               configurationIssues.Count == 0 && packageReady && credentialConfigured;
        var mediaHealth = teamsMedia is null
            ? new TeamsMeetingMediaHealth(options.AudioEnabled, false, false, options.MediaRoute, "degraded",
                TeamsPresenterReadinessReasonCodes.MediaHostNotVerified)
            : await teamsMedia.GetHealthAsync(cancellationToken);
        var audioReady = callControlReady && mediaHealth.Available;
        var mediaHostStatus = mediaHost?.GetStatus();
        var mediaHostReady = !options.AudioEnabled || mediaHostStatus?.AcceptingNewCalls == true;
        var sharedStageReady = options.Enabled && options.SharedStageEnabled && configurationIssues.Count == 0 &&
                               packageReady && callbackReady;

        var checks = new List<TeamsPresenterReadinessCheckDto>
        {
            Check(TeamsPresenterReadinessCheckNames.Configuration, configurationIssues.Count == 0,
                TeamsPresenterReadinessReasonCodes.ConfigurationInvalid,
                configurationIssues.Count == 0 ? TeamsOrganizerText.Get("ReadinessTeamsPresenterConfigurationPassedFailClosed") : SafeIssueSummary(configurationIssues)),
            Check(TeamsPresenterReadinessCheckNames.Identity,
                !configurationIssues.Any(issue => issue.Code.Contains("_id_", StringComparison.Ordinal)),
                TeamsPresenterReadinessReasonCodes.IdentityInvalid,
                TeamsOrganizerText.Get("ReadinessTeamsBotAndWebApplicationIds")),
            Check(TeamsPresenterReadinessCheckNames.Urls,
                !configurationIssues.Any(issue => issue.Code.Contains("url", StringComparison.Ordinal) ||
                                                  issue.Code.Contains("origin_invalid", StringComparison.Ordinal) ||
                                                  issue.Code == "web_application_resource_invalid"),
                TeamsPresenterReadinessReasonCodes.UrlInvalid,
                TeamsOrganizerText.Get("ReadinessAllTeamsPresenterContentConsentMetadata")),
            Check(TeamsPresenterReadinessCheckNames.Domains,
                !configurationIssues.Any(issue => issue.Code.Contains("origin_mismatch", StringComparison.Ordinal)),
                TeamsPresenterReadinessReasonCodes.DomainMismatch,
                TeamsOrganizerText.Get("ReadinessConfiguredCallbackAndContentUrlsMust")),
            Check(TeamsPresenterReadinessCheckNames.MediaRoute, !requestsCalling || approvedRoute,
                TeamsPresenterReadinessReasonCodes.MediaRouteNotApproved,
                requestsCalling
                    ? TeamsOrganizerText.Get("ReadinessCallingCapabilitiesRequireAnExplicitlyApproved")
                    : TeamsOrganizerText.Get("ReadinessNoTeamsCallingOrMediaCapability")),
            Check(TeamsPresenterReadinessCheckNames.Credential, credentialConfigured,
                TeamsPresenterReadinessReasonCodes.CredentialMissing,
                TeamsOrganizerText.Get("ReadinessConfigureManagedIdentityWorkloadIdentityA")),
            Check(TeamsPresenterReadinessCheckNames.Package, packageReady,
                TeamsPresenterReadinessReasonCodes.PackageInvalid,
                packageReady
                    ? string.Format(TeamsOrganizerText.Get("ValidManifest"), TeamsPresenterPackageBuilder.ManifestVersion)
                    : SafePackageIssueSummary(packageIssues)),
            Check(TeamsPresenterReadinessCheckNames.TenantApproval, consentReady,
                registration?.FailureCode ?? TeamsPresenterReadinessReasonCodes.TenantApprovalNotVerified,
                registration is null
                    ? TeamsOrganizerText.Get("ReadinessSelectACompanyWithAnExplicit")
                    : consentReady ? TeamsOrganizerText.Get("ReadinessTenantAdministratorConsentWasVerified") : TeamsOrganizerText.Get("ReadinessTenantAdministratorConsentIsPendingRejected")),
            Check(TeamsPresenterReadinessCheckNames.Token, permissionsReady && registration?.PermissionsVerifiedUtc is not null,
                registration?.FailureCode ?? TeamsPresenterReadinessReasonCodes.TokenNotVerified,
                permissionsReady ? TeamsOrganizerText.Get("ReadinessAnAppOnlyGraphTokenWas") : TeamsOrganizerText.Get("ReadinessNoCurrentAppOnlyTokenPermission"),
                permissionsReady ? null : 300),
            Check(TeamsPresenterReadinessCheckNames.Permissions, permissionsReady,
                registration?.FailureCode ?? TeamsPresenterReadinessReasonCodes.PermissionsNotVerified,
                permissionsReady
                    ? TeamsOrganizerText.Get("ReadinessTheTokenContainsExactlyTheApproved")
                    : TeamsOrganizerText.Get("ReadinessTheRequiredTeamsApplicationPermissionsAre")),
            Check(TeamsPresenterReadinessCheckNames.TenantPolicy, policyReady,
                TeamsPresenterReadinessReasonCodes.TenantPolicyNotVerified,
                policyReady
                    ? TeamsOrganizerText.Get("ReadinessAPlatformAdministratorAttestedTheRequired")
                    : TeamsOrganizerText.Get("ReadinessTenantTeamsPolicyConfigurationHasNot")),
            Check(TeamsPresenterReadinessCheckNames.CallbackAuthentication, callbackReady,
                TeamsPresenterReadinessReasonCodes.CallbackAuthenticationNotReady,
                callbackReady
                    ? TeamsOrganizerText.Get("ReadinessSignedCallbackIdentityCanResolveTo")
                    : TeamsOrganizerText.Get("ReadinessCallbackIdentityRemainsBlockedUntilTenant")),
            Check(TeamsPresenterReadinessCheckNames.CallControl, callControlReady,
                callControlReady ? TeamsPresenterReadinessReasonCodes.Ready : TeamsPresenterReadinessReasonCodes.CallControlNotImplemented,
                callControlReady
                    ? TeamsOrganizerText.Get("ReadinessDurableGraphCallControlAuthenticatedCallbacks")
                    : TeamsOrganizerText.Get("ReadinessCallControlRequiresValidConfigurationAnd")),
            Check(TeamsPresenterReadinessCheckNames.SharedStage, sharedStageReady,
                TeamsPresenterReadinessReasonCodes.SharedStageNotImplemented,
                sharedStageReady
                    ? TeamsOrganizerText.Get("ReadinessTheTeamsHostedBlazorStageAnd")
                    : TeamsOrganizerText.Get("ReadinessTheSharedStageRequiresItsFeature")),
            Check(TeamsPresenterReadinessCheckNames.MediaHost, mediaHostReady,
                mediaHostStatus?.State == TeamsMediaHostStates.Draining
                    ? TeamsPresenterReadinessReasonCodes.MediaHostDraining
                    : mediaHostStatus?.Checks.FirstOrDefault(check => !check.Ready)?.ReasonCode ??
                      mediaHealth.ReasonCode ?? TeamsPresenterReadinessReasonCodes.MediaHostNotVerified,
                mediaHostReady
                    ? string.Format(TeamsOrganizerText.Get("MediaAccepting"), mediaHostStatus?.MediaSdkVersion ?? mediaHealth.SdkVersion ?? TeamsOrganizerText.Get("Unknown"))
                    : TeamsOrganizerText.Get("ReadinessTheAzureMediaHostIsDisabled")),
            Check(TeamsPresenterReadinessCheckNames.Rollout, rollout?.Allowed == true,
                rollout?.ReasonCode ?? TeamsPresenterReadinessReasonCodes.ProductionDisabled,
                rollout?.Message ?? TeamsOrganizerText.Get("ReadinessSelectACompanyToEvaluateIts"))
        };

        var configuredCapabilities = new TeamsPresenterCapabilityStateDto(
            options.CallControlEnabled, options.AudioEnabled, options.SharedStageEnabled, options.VisualMediaEnabled);
        var liveCallingReady = callControlReady && (!options.AudioEnabled || audioReady && mediaHostReady) &&
                               (rollout?.Allowed ?? false);
        var result = new TeamsPresenterReadinessDto(
            timeProvider.GetUtcNow().UtcDateTime,
            options.Enabled,
            packageReady,
            LiveCallingReady: liveCallingReady,
            Normalize(options.MediaRoute, "disabled"),
            Normalize(options.PackageVersion, "invalid"),
            Normalize(options.TenantMode, "invalid"),
            configuredCapabilities,
            new TeamsPresenterCapabilityStateDto(callControlReady, audioReady && mediaHostReady, sharedStageReady,
                options.VisualMediaEnabled && audioReady && mediaHostReady),
            checks,
            registration,
            rollout);

        Evaluations.Add(1, new KeyValuePair<string, object?>("enabled", options.Enabled));
        RecordStateChange(result);
        return result;
    }

    private void RecordStateChange(TeamsPresenterReadinessDto readiness)
    {
        var fingerprint = string.Join('|', readiness.Enabled, readiness.PackageReady, readiness.LiveCallingReady,
            readiness.MediaRoute, readiness.TenantRegistration?.Status ?? "none",
            string.Join(',', readiness.Checks.Where(check => !check.Ready).Select(check => check.ReasonCode)));
        var previous = Interlocked.Exchange(ref lastFingerprint, fingerprint);
        if (string.Equals(previous, fingerprint, StringComparison.Ordinal)) return;
        StateChanges.Add(1,
            new KeyValuePair<string, object?>("enabled", readiness.Enabled),
            new KeyValuePair<string, object?>("package_ready", readiness.PackageReady),
            new KeyValuePair<string, object?>("live_calling_ready", readiness.LiveCallingReady));
        logger.LogInformation(
            "Teams presenter readiness changed: enabled={Enabled}, packageReady={PackageReady}, liveCallingReady={LiveCallingReady}, route={MediaRoute}, registrationState={RegistrationState}, blockingChecks={BlockingChecks}.",
            readiness.Enabled, readiness.PackageReady, readiness.LiveCallingReady, readiness.MediaRoute,
            readiness.TenantRegistration?.Status ?? "none",
            string.Join(',', readiness.Checks.Where(check => !check.Ready).Select(check => check.Name)));
    }

    private static TeamsPresenterReadinessCheckDto Check(
        string name, bool ready, string failureCode, string message, int? retryAfterSeconds = null) =>
        new(name, ready, ready ? "ready" : "blocked", ready ? TeamsPresenterReadinessReasonCodes.Ready : failureCode, message,
            ready ? null : retryAfterSeconds);

    private static TeamsPresenterReadinessCheckDto Pending(string name, string reasonCode, string message) =>
        new(name, false, "not_verified", reasonCode, message);

    private static string SafeIssueSummary(IReadOnlyList<TeamsPresenterConfigurationIssue> issues) =>
        string.Join(' ', issues.Take(3).Select(issue => issue.Message));

    private static string SafePackageIssueSummary(IReadOnlyList<TeamsPresenterPackageValidationIssue> issues) =>
        string.Join(' ', issues.Take(3).Select(issue => issue.Message));

    private static bool IsConfiguredReference(string? value) =>
        !string.IsNullOrWhiteSpace(value) && !value.Contains('<') && !value.Contains('>') &&
        !value.Contains("placeholder", StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}
