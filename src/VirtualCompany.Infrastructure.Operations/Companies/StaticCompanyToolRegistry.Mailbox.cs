using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class StaticCompanyToolRegistry
{
    private static IReadOnlyList<ToolDefinitionManifest> MailboxToolDefinitions { get; } =
    [
        MailboxDefinition(AgentMailboxEmailTools.ListSenders, ToolActionType.Read, MailboxSchema([]),
            "List the requesting user's connected email inboxes eligible to send.",
            "Return the eligible sender connection IDs and email addresses.", "Which connected inboxes can I send from?"),
        MailboxDefinition(AgentMailboxEmailTools.ListDrafts, ToolActionType.Read, MailboxSchema([]),
            "List the requesting user's saved email drafts and delivery statuses.",
            "Return recent saved drafts with their IDs and versions for follow-up.", "List my email drafts."),
        MailboxDefinition(AgentMailboxEmailTools.GetDraft, ToolActionType.Read, MailboxSchema(["draftId"], draft: true),
            "Read a saved email draft, including its body, exact version and delivery status.",
            "Return the stored email and its current status.", "Show this draft. Was this email delivered?"),
        MailboxDefinition(AgentMailboxEmailTools.CreateDraft, ToolActionType.Recommend,
            MailboxSchema(["subject", "body"], content: true),
            "Prepare and save an editable email draft in Virtual Company with a connected sender.",
            "Save a reviewable draft. This tool performs no delivery.", "Prepare an email to this contact from my connected inbox."),
        MailboxDefinition(AgentMailboxEmailTools.EditDraft, ToolActionType.Recommend,
            MailboxSchema(["draftId", "expectedVersion"], draft: true, version: true, content: true),
            "Revise the sender, recipient, subject or body of an existing saved email draft. Omit unchanged fields.",
            "Save a new reviewable draft version. Previous send approvals do not authorize the edit.", "Change the subject of that saved email."),
        MailboxDefinition(AgentMailboxEmailTools.SendDraft, ToolActionType.Execute,
            MailboxSchema(["draftId", "expectedVersion"], draft: true, version: true),
            "Request approval to send an existing email draft from its connected mailbox, preserving its exact version.",
            "Approval queues delivery. Check the draft status to learn whether the provider accepted it.", "Send that saved email draft.",
            requiresApproval: true)
    ];

    private static ToolDefinitionManifest MailboxDefinition(string name, ToolActionType action, JsonObject input,
        string purpose, string result, string example, bool requiresApproval = false) =>
        new(name, "1.0.0", action, input, ParseSchema("""
            {
              "type":"object",
              "required":["schemaVersion","status","success","userSafeSummary","data"],
              "properties":{
                "schemaVersion":{"type":"string"}, "status":{"type":"string"},
                "success":{"type":"boolean"}, "userSafeSummary":{"type":"string"},
                "data":{"type":"object","properties":{"result":{"type":"object","required":["items"],
                  "properties":{"items":{"type":"array","items":{"type":"object"}}}}}}
              }
            }
            """), SensitiveAction: requiresApproval,
            SelectionMetadata: new(purpose, action.ToStorageValue(),
                [name == AgentMailboxEmailTools.ListSenders ? "mailbox_connection" : AgentMailboxEmailTools.DraftRecordType],
                requiresApproval ? "Queues external delivery only after interactive human review."
                    : action == ToolActionType.Recommend ? "Saves an internal email draft." : "Read only.",
                [], 0,
                requiresApproval ? "An explicit send request is required." : "None.",
                requiresApproval ? "Always requires human approval." : "No additional approval.",
                result, [example], []));

    private static JsonObject MailboxSchema(string[] required, bool draft = false, bool version = false, bool content = false)
    {
        var properties = new JsonObject();
        if (draft)
            properties["draftId"] = new JsonObject
            {
                ["type"] = "string", ["format"] = "uuid", ["x-chat-record-type"] = AgentMailboxEmailTools.DraftRecordType
            };
        if (version)
            properties["expectedVersion"] = new JsonObject
            {
                ["type"] = "integer", ["minimum"] = 1, ["maximum"] = int.MaxValue,
                ["x-chat-record-version"] = AgentMailboxEmailTools.DraftRecordType
            };
        if (content)
        {
            properties["senderConnectionId"] = ParseSchema("""{"type":"string","format":"uuid","description":"Use the specified connected sender. Omit to use the sole authorized sender for a new draft or retain the existing sender on edit."}""");
            properties["senderEmail"] = ParseSchema("""{"type":"string","maxLength":320,"description":"Use the connected sender address the user selected. If senderConnectionId is also given, the two must match."}""");
            properties["recipient"] = ParseSchema("""{"type":"string","maxLength":320,"description":"One recipient email address. Omit if unknown when creating a draft or unchanged when editing."}""");
            properties["subject"] = ParseSchema("""{"type":"string","minLength":1,"maxLength":200}""");
            properties["body"] = ParseSchema("""{"type":"string","minLength":1,"maxLength":8000,"description":"Plain-text email body, with real line breaks."}""");
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray(required.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
            ["properties"] = properties
        };
    }
}
