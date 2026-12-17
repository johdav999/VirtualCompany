using Microsoft.Extensions.Localization;
using VirtualCompany.Web.Localization.Shared;
using System.Text.Json;

namespace VirtualCompany.Web.Services;

public sealed record ApiProblemPresentation(string Message, string? TraceId, bool IsKnownCode);

public static class LocalizedProblemPresenter
{
    private static readonly IReadOnlyDictionary<string, string> Keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["identity.company_context_required"] = "ProblemCompanyContextRequired",
        ["finance.approval.conflict"] = "ProblemFinanceApprovalConflict",
        ["finance.approval.validation_failed"] = "ProblemValidationFailed"
        , ["agent.validation_failed"] = "ProblemValidationFailed"
        , ["document.processing_failed"] = "ProblemDocumentProcessingFailed"
        , ["finance.request.invalid"] = "ProblemFinanceRequestInvalid"
        , ["sales.request.invalid"] = "ProblemSalesRequestInvalid"
        , ["support.request.invalid"] = "ProblemSupportRequestInvalid"
        , ["support.reply.draft_changed"] = "ProblemSupportReplyDraftChanged"
        , ["support.reply.sender_review"] = "ProblemSupportSenderReview"
        , ["support.reply.mailbox_changed"] = "ProblemSupportOriginalMailbox"
        , ["support.reply.recipient_unverified"] = "ProblemSupportUnverifiedRecipient"
        , ["support.reply.queue_unavailable"] = "ProblemSupportReplyQueueUnavailable"
        , ["support.reply.submission_busy"] = "ProblemSupportReplySubmissionBusy"
        , ["integration.configuration_required"] = "ProblemIntegrationConfigurationRequired"
        , ["resource.not_found"] = "ProblemResourceNotFound"
        , ["communication.language_invalid"] = "ProblemCommunicationLanguageInvalid"
        , ["discord_invalid_channel_link"] = "ProblemDiscordInvalidChannelLink"
        , ["discord_intake_read_permissions"] = "ProblemDiscordIntakeReadPermissions"
        , ["discord_intake_send_permissions"] = "ProblemDiscordIntakeSendPermissions"
        , ["discord_intake_channel_access"] = "ProblemDiscordIntakeChannelAccess"
        , ["discord_bot_permissions"] = "ProblemDiscordBotPermissions"
        , ["discord_intake_agent_required"] = "ProblemDiscordIntakeAgentRequired"
        , ["discord_intake_ai_unavailable"] = "ProblemDiscordIntakeAiUnavailable"
        , ["discord_settings_scope"] = "ProblemDiscordSettingsScope"
        , ["discord_busy"] = "ProblemDiscordBusy"
    };

    private static readonly IReadOnlyDictionary<string, string> DiscordPermissionKeys = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["view_channel"] = "DiscordPermissionViewChannel",
        ["read_message_history"] = "DiscordPermissionReadHistory",
        ["manage_channels"] = "DiscordPermissionManageChannels",
        ["send_messages"] = "DiscordPermissionSendMessages",
        ["embed_links"] = "DiscordPermissionEmbedLinks"
    };

    public static ApiProblemPresentation Present(
        string? code,
        string? fallbackDetail,
        string? traceId,
        IStringLocalizer<CommonResources> text,
        IReadOnlyDictionary<string, JsonElement>? arguments = null)
    {
        if (!string.IsNullOrWhiteSpace(code) && Keys.TryGetValue(code, out var key))
        {
            if (IsDiscordPermissionProblem(code) &&
                FormatDiscordPermissions(arguments, text) is { } permissions)
                return new(permissions, traceId, true);

            var values = arguments?.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => SafeValue(x.Value)).ToArray() ?? [];
            return new(values.Length == 0 ? text[key] : text[key, values], traceId, true);
        }

        var message = string.IsNullOrWhiteSpace(fallbackDetail) ? text["ProblemUnknown"] : fallbackDetail.Trim();
        return new(message, traceId, false);
    }

    internal static bool IsDiscordPermissionProblem(string? code) =>
        code is "discord_intake_read_permissions" or "discord_intake_send_permissions" or "discord_intake_channel_access" or "discord_bot_permissions";

    private static string? FormatDiscordPermissions(IReadOnlyDictionary<string, JsonElement>? arguments, IStringLocalizer<CommonResources> text)
    {
        string? Argument(string name) => arguments is not null && arguments.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

        var target = Argument("channel");
        var permissionIds = Argument("permissions")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var scopeKey = Argument("scope") switch
        {
            "channel" => "ProblemDiscordPermissionsAtChannel",
            "category" => "ProblemDiscordPermissionsAtCategory",
            "server" => "ProblemDiscordPermissionsAtServer",
            _ => null
        };
        if (string.IsNullOrWhiteSpace(target) || scopeKey is null || permissionIds is not { Length: > 0 } ||
            permissionIds.Any(id => !DiscordPermissionKeys.ContainsKey(id)))
            return null;

        var permissionNames = permissionIds.Select(id => text[DiscordPermissionKeys[id]].Value);
        return text[scopeKey, target, string.Join(", ", permissionNames)];
    }

    private static object SafeValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
        JsonValueKind.Number when value.TryGetDecimal(out var number) => number,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => string.Empty
    };
}
