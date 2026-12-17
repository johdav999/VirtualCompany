using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Companies;

internal sealed record SharedAgentChatTurn(string Operation, Guid? AgentId, Guid[] DirectoryIds, string Request, bool Swedish,
    Guid? RecordSetId = null, int RecordPosition = 0)
{
    internal const string RouteCapability = "shared_agent_chat_route";
    internal const string CatalogueCapability = "shared_agent_chat_catalogue";
    internal const string ToolOperation = "tool";
    internal const string ComposeOperation = "compose";
    internal const string MailboxDraftOperation = "mailbox_draft";
    internal const string MailboxSendOperation = "mailbox_send";
    internal const string ReplyToKey = "reply_to_message_id";
    internal const string ResolvedRequestKey = "resolved_request";
    internal const string OperationKey = "shared_chat_operation";
    internal bool IsCompose => Operation == ComposeOperation;
    internal bool IsMailbox => Operation is MailboxDraftOperation or MailboxSendOperation;
    internal const string ReplyFormatInstruction = """
        Lead with the answer. Keep a simple reply to one short paragraph. For a longer reply, use short paragraphs,
        Markdown lists for multiple items, and descriptive headings only when they help the reader find information.
        Put any relevant recommendation or next step where the reader can find it quickly. Avoid tables in the narrow chat panel.
        """;

    internal static readonly JsonObject RouteSchema = JsonNode.Parse("""
        {
          "type":"object","additionalProperties":false,
          "required":["state","operation","agentId","directoryIds","request","language","recordSetId"],
          "properties":{
            "state":{"type":"string","enum":["ready"]},
            "operation":{"type":"string","enum":["catalogue","directory","tool","reply","compose","mailbox_draft","mailbox_send"]},
            "agentId":{"type":"string","maxLength":36},
            "directoryIds":{"type":"array","maxItems":50,"items":{"type":"string","maxLength":36}},
            "request":{"type":"string","minLength":1,"maxLength":2000},
            "language":{"type":"string","enum":["en","sv"]},
            "recordSetId":{"type":"string","maxLength":36},
            "recordPosition":{"type":"integer","minimum":0,"maximum":20}
          }
        }
        """)!.AsObject();

    internal static SharedAgentChatTurn? Read(AgentReasoningResult result)
    {
        if (result.Status != AgentAiRunStatuses.Completed || result.StructuredResult is not { } output ||
            ReadText(output["operation"]) is not ("catalogue" or "directory" or ToolOperation or "reply" or ComposeOperation or
                MailboxDraftOperation or MailboxSendOperation) ||
            ReadText(output["request"]) is not { Length: > 0 and <= 2000 } request)
            return null;

        return new(ReadText(output["operation"])!, ReadId(output["agentId"]),
            output["directoryIds"] is JsonArray ids
                ? ids.Select(ReadId).OfType<Guid>().Distinct().ToArray() : [],
            request, ReadText(output["language"]) == "sv", ReadId(output["recordSetId"]),
            output["recordPosition"] is JsonValue position && position.TryGetValue<int>(out var value) ? value : 0);
    }

    internal string Text(string english, string swedish) => Swedish ? swedish : english;

    internal string AnswerDirectory(IReadOnlyList<Agent> roster)
    {
        var matches = roster.Where(agent => DirectoryIds.Contains(agent.Id)).ToArray();
        if (matches.Length == 0)
            return Text("No agent is listed for that role in the company roster.",
                "Ingen agent är registrerad för den rollen i företaget.");
        if (matches is [var match])
            return Text($"{match.DisplayName} is the {match.RoleName}.", $"{match.DisplayName} har rollen {match.RoleName}.");

        var names = string.Join(", ", matches.Select(agent => $"{agent.DisplayName} ({agent.RoleName})"));
        return Text($"Several agents match that role. Which one do you mean? {names}.",
            $"Flera agenter matchar rollen. Vilken menar du? {names}.");
    }

    internal static string? ReadText(JsonNode? value) =>
        value is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : null;

    private static Guid? ReadId(JsonNode? value) => Guid.TryParse(ReadText(value), out var id) ? id : null;
}
