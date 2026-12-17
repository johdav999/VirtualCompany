using System.Text.Json.Nodes;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Companies;

internal static class SharedAgentChatMailboxReply
{
    internal static bool IsCompletedSend(ToolExecutionAttempt attempt) => attempt is
        { Scope: AgentMailboxEmailTools.Scope, ToolName: AgentMailboxEmailTools.SendDraft, Status: ToolExecutionStatus.Executed };

    internal static string? Render(ToolExecutionAttempt? attempt, bool swedish, string? deliveryStatus = null)
    {
        if (attempt?.Scope != AgentMailboxEmailTools.Scope ||
            attempt.ResultPayload.GetValueOrDefault("payload") is not JsonObject payload)
            return null;

        var summary = Read(payload, "userSafeSummary");
        if (attempt.Status is ToolExecutionStatus.Failed or ToolExecutionStatus.Denied)
            return summary;
        if (attempt.Status != ToolExecutionStatus.Executed || payload["data"]?["result"]?["items"] is not JsonArray list)
            return null;

        var items = list.OfType<JsonObject>().ToArray();
        if (items.Length == 0)
            return summary;

        var title = attempt.ToolName switch
        {
            AgentMailboxEmailTools.ListSenders => Text("Connected senders", "Anslutna avsändare", swedish),
            AgentMailboxEmailTools.ListDrafts => Text("Email drafts", "E-postutkast", swedish),
            AgentMailboxEmailTools.CreateDraft => Text("Email draft saved", "E-postutkast sparat", swedish),
            AgentMailboxEmailTools.EditDraft => Text("Email draft updated", "E-postutkast uppdaterat", swedish),
            _ => Text("Email", "E-post", swedish)
        };

        if (attempt.ToolName == AgentMailboxEmailTools.ListSenders)
            return $"### {title}\n\n{string.Join("\n", items.Select(item => $"- {Read(item, "emailAddress")}"))}";
        if (attempt.ToolName == AgentMailboxEmailTools.ListDrafts)
            return $"### {title}\n\n{string.Join("\n", items.Select(item => $"- {Read(item, "subject")} · {Status(Read(item, "status"), swedish)}"))}";

        var draft = items[0];
        var status = IsCompletedSend(attempt) ? deliveryStatus : Read(draft, "status");
        var sections = new List<string>
        {
            $"### {title}",
            $"{Text("Status", "Status", swedish)}: {Status(status, swedish)}",
            $"{Text("From", "Från", swedish)}: {Read(draft, "senderEmail")}",
            $"{Text("To", "Till", swedish)}: {Read(draft, "recipient") ?? Text("Select a recipient", "Ange en mottagare", swedish)}",
            $"{Text("Subject", "Ämne", swedish)}: {Read(draft, "subject")}"
        };
        if (attempt.ToolName != AgentMailboxEmailTools.SendDraft && Read(draft, "body") is { } body)
            sections.Add(body);
        return string.Join("\n\n", sections);
    }

    internal static string Sent(bool swedish) =>
        Text("Sent (accepted by the mail provider)", "Skickat (accepterat av e-postleverantören)", swedish);

    private static string Status(string? status, bool swedish) => status switch
    {
        "draft" => Text("Draft for review", "Utkast för granskning", swedish),
        "queued" => Text("Queued for delivery", "Köad för utskick", swedish),
        "sending" => Text("Submitting to the mail provider", "Skickas till e-postleverantören", swedish),
        AgentEmailDraftStatus.Accepted => Sent(swedish),
        "reconciliation_required" => Text("Check the delivery outcome before retrying", "Kontrollera leveransen före ett nytt försök", swedish),
        "failed" => Text("Delivery failed", "Utskicket misslyckades", swedish),
        _ => Text("Delivery status unavailable", "Leveransstatus saknas", swedish)
    };

    private static string Text(string english, string swedish, bool useSwedish) => useSwedish ? swedish : english;

    private static string? Read(JsonObject entry, string key) => SharedAgentChatTurn.ReadText(entry[key]);
}
