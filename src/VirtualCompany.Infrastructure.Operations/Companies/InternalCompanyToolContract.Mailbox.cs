using System.Globalization;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class InternalCompanyToolContract
{
    private async Task<InternalToolExecutionResponse> ExecuteMailboxToolAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        if (_emailDrafts is null)
            return MailboxToolMessages.Failed("mailbox_service_unavailable");
        if (request.ActorUserId is not Guid userId || userId == Guid.Empty ||
            !string.Equals(request.Scope, AgentMailboxEmailTools.Scope, StringComparison.OrdinalIgnoreCase))
            return MailboxToolMessages.Failed("mailbox_access_denied");

        var tool = request.ToolName.Trim().ToLowerInvariant();
        var action = tool switch
        {
            AgentMailboxEmailTools.CreateDraft or AgentMailboxEmailTools.EditDraft => ToolActionType.Recommend,
            AgentMailboxEmailTools.SendDraft => ToolActionType.Execute,
            _ => ToolActionType.Read
        };
        if (request.ActionKind != action)
            return MailboxToolMessages.Failed("mailbox_access_denied");

        try
        {
            if (tool == AgentMailboxEmailTools.ListSenders)
            {
                var senders = await _emailDrafts.ListSendersAsync(request.CompanyId, userId, ct);
                return MailboxResult(request, senders, MailboxToolMessages.Text("Connected senders retrieved.", "Anslutna avsändare har hämtats."));
            }
            if (tool == AgentMailboxEmailTools.ListDrafts)
            {
                var drafts = await _emailDrafts.ListDraftsAsync(request.CompanyId, userId, ct);
                return MailboxResult(request, drafts.Select(draft => DraftRow(draft, includeBody: false)).ToArray(),
                    MailboxToolMessages.Text("Saved email drafts retrieved.", "Sparade e-postutkast har hämtats."));
            }

            var input = new AgentEmailDraftInput(ReadGuid(request.Payload, "senderConnectionId"),
                MailboxField(request, "recipient"), MailboxField(request, "subject"), MailboxField(request, "body"))
            { SenderEmail = MailboxField(request, "senderEmail") };
            if (tool == AgentMailboxEmailTools.CreateDraft)
            {
                var draft = await _emailDrafts.CreateAsync(request.CompanyId, userId, request.ExecutionId, input, ct);
                return MailboxResult(request, new[] { DraftRow(draft) }, MailboxToolMessages.Text("Email draft saved.", "E-postutkastet har sparats."));
            }

            if (ReadGuid(request.Payload, "draftId") is not Guid draftId)
                return MailboxToolMessages.Failed("mailbox_email_draft_not_found");
            if (tool == AgentMailboxEmailTools.GetDraft)
            {
                var draft = await _emailDrafts.GetDraftAsync(request.CompanyId, userId, draftId, ct);
                return draft is null ? MailboxToolMessages.Failed("mailbox_email_draft_not_found")
                    : MailboxResult(request, new[] { DraftRow(draft) }, MailboxToolMessages.Text("Email draft retrieved.", "E-postutkastet har hämtats."));
            }

            if (ReadInt(request.Payload, "expectedVersion") is not int version || version <= 0)
                return MailboxToolMessages.Failed("mailbox_email_draft_stale");
            if (tool == AgentMailboxEmailTools.EditDraft)
            {
                var draft = await _emailDrafts.EditAsync(request.CompanyId, userId, draftId, version, input, ct);
                return MailboxResult(request, new[] { DraftRow(draft) }, MailboxToolMessages.Text("Email draft updated.", "E-postutkastet har uppdaterats."));
            }

            if (request.ApprovedRequestId is not Guid approvalId || approvalId == Guid.Empty)
                return MailboxToolMessages.Failed("mailbox_email_approval_required");
            var queued = await _emailDrafts.QueueSendAsync(request.CompanyId, userId, draftId, version, approvalId, ct);
            return MailboxResult(request, new[] { DraftRow(queued) },
                MailboxToolMessages.Text("Email delivery is queued.", "E-postleveransen har köats."));
        }
        catch (AgentEmailDraftException error)
        {
            return MailboxToolMessages.Failed(error.ReasonCode);
        }
        catch (UnauthorizedAccessException)
        {
            return MailboxToolMessages.Failed("mailbox_access_denied");
        }
    }

    private static InternalToolExecutionResponse MailboxResult<T>(InternalToolExecutionRequest request, IReadOnlyList<T> rows, string summary) =>
        InternalToolExecutionResponse.Succeeded(summary, new Dictionary<string, JsonNode?> { ["result"] = Serialize(new { items = rows }) },
            Metadata(request, "agent_mailbox_drafts"));

    private static string? MailboxField(InternalToolExecutionRequest request, string key) =>
        request.Payload.GetValueOrDefault(key) is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static object DraftRow(AgentEmailDraftView draft, bool includeBody = true) => new
    {
        recordType = AgentMailboxEmailTools.DraftRecordType,
        recordId = draft.DraftId,
        recordVersion = draft.Version,
        draft.SenderConnectionId,
        draft.SenderEmail,
        draft.Recipient,
        draft.Subject,
        Body = includeBody ? draft.Body : null,
        draft.Status,
        draft.FailureCode,
        draft.ProviderMessageId
    };
}

internal static class MailboxToolMessages
{
    internal static string Text(string english, string swedish) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv" ? swedish : english;

    internal static InternalToolExecutionResponse Failed(string code) =>
        InternalToolExecutionResponse.Failed(ToolExecutionStatus.Failed.ToStorageValue(), code, Explain(code));

    internal static string DescribeDeliveryFailure(string? code) => code switch
    {
        "mailbox_email_placeholders_unresolved" => Text(
            "Email blocked before sending. Replace the placeholders in the draft in Agent chat, then request approval for the revised email.",
            "Utskicket stoppades. Ersätt platshållarna i utkastet i agentchatten och begär sedan godkännande för det uppdaterade meddelandet."),
        "mailbox_email_recipient_required" or "mailbox_email_recipient_invalid" => Text(
            "Email blocked before sending. Correct the recipient address and request a new approval.",
            "Utskicket stoppades. Korrigera mottagaradressen och begär ett nytt godkännande."),
        "mailbox_sender_unavailable" or "mailbox_sender_changed" or "mailbox_email_delivery_permission_changed" => Text(
            "Email delivery was blocked. Verify the inbox connection and send permissions, then request a new approval.",
            "Utskicket stoppades. Kontrollera postlådans anslutning och sändningsbehörighet och begär sedan ett nytt godkännande."),
        _ => Text(
            "Email delivery failed. Check the connected inbox and review the draft before requesting a new send.",
            "E-postleveransen misslyckades. Kontrollera den anslutna postlådan och granska utkastet innan du begär ett nytt utskick.")
    };

    internal static string Explain(string code) => code switch
    {
        "mailbox_service_unavailable" => Text("Email drafting is unavailable.", "Det går inte att skapa e-postutkast just nu."),
        "mailbox_access_denied" => Text("This mailbox action is unavailable to the requesting user.", "Den begärande användaren har inte behörighet till den här postlådeåtgärden."),
        "mailbox_sender_unavailable" => Text("Connect or choose an inbox with permission to send.", "Anslut eller välj en inkorg med behörighet att skicka e-post."),
        "mailbox_sender_required" => Text("Choose which connected inbox to use as the sender.", "Välj vilken ansluten inkorg som ska användas som avsändare."),
        "mailbox_email_draft_not_found" => Text("The saved email draft could not be found.", "Det sparade e-postutkastet hittades inte."),
        "mailbox_email_draft_stale" => Text("Open the current draft version and review it again.", "Öppna den aktuella versionen av utkastet och granska den igen."),
        "mailbox_email_draft_locked" => Text("This email draft has already been submitted for delivery.", "E-postutkastet har redan lämnats in för leverans."),
        "mailbox_email_recipient_invalid" or "mailbox_email_recipient_required" => Text("Enter a valid recipient email address.", "Ange en giltig e-postadress för mottagaren."),
        "mailbox_email_subject_invalid" => Text("Enter a valid email subject.", "Ange en giltig ämnesrad."),
        "mailbox_email_body_invalid" => Text("Enter the email text.", "Ange e-postmeddelandets text."),
        "mailbox_email_placeholders_unresolved" => Text(
            "The draft still contains placeholders. Update it before requesting send approval.",
            "Utkastet innehåller fortfarande platshållare. Uppdatera det innan du begär godkännande för utskick."),
        "mailbox_email_approval_required" => Text("The current email draft requires an approved send request.", "Det aktuella e-postutkastet kräver ett godkänt utskick."),
        _ => Text("The email action could not be completed.", "E-poståtgärden kunde inte slutföras.")
    };
}
