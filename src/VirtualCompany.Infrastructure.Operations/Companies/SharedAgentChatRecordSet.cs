using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Companies;

internal sealed record SharedAgentChatRecordSet(Guid Id, Guid AgentId, string? Scope, string RecordType,
    string Request, Guid[] RecordIds, DateTime CreatedUtc, int? RecordVersion = null, string? DisplayName = null,
    JsonObject? DraftPreview = null, string? FullDraftBody = null, string?[]? References = null,
    IReadOnlyDictionary<Guid, SharedAgentChatInvoiceDraftEvidence.Draft>? InvoiceDrafts = null,
    bool IsFromPreviousQuestion = false, JsonObject? SupplierBillPreparation = null,
    JsonObject? CustomerInvoiceWorkflow = null, JsonObject? SupplierBillPaymentProposal = null,
    JsonObject? FinanceWorkflow = null)
{
    private static readonly JsonSerializerOptions SourceJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal AgentAiSource ToSource(bool includeIds) => new(Id.ToString("D"), "previous_tool_record_set",
        "Records returned by a previous tool reply to this user",
        JsonSerializer.Serialize(new
        {
            AgentId, Scope, RecordType,
            PreviousRequest = RecordType == AgentMailboxEmailTools.DraftRecordType && Request.Length > 420 ? Request[..420] : Request,
            Count = RecordIds.Length, DisplayName,
            References,
            RecordIds = includeIds && RecordIds.Length <= 20 ? RecordIds : null,
            RecordVersion = includeIds ? RecordVersion : null,
            Draft = includeIds ? DraftPreview : null,
            FinanceWorkflow = includeIds ? FinanceWorkflow : null
        }, SourceJson), CreatedUtc);

    internal static IEnumerable<SharedAgentChatRecordSet> Read(Message reply, ToolExecutionAttempt attempt)
    {
        var request = CompanySharedAgentChatService.ReadString(reply, SharedAgentChatTurn.ResolvedRequestKey) ?? attempt.ToolName;
        if (SharedAgentChatTools.ReadFinanceWorkflowRecord(attempt) is { } workflow)
        {
            yield return new(CompanySharedAgentChatService.ChatId($"chat-record-set:{workflow.RecordType}",
                    reply.CompanyId, reply.Id, attempt.Id), attempt.AgentId, attempt.Scope, workflow.RecordType,
                request, [workflow.Id], reply.CreatedUtc, FinanceWorkflow: workflow.Facts);
            if (workflow.RecordType != FinancePlanningReferenceTypes.FinanceMailboxConnection)
                yield break;
        }
        var payload = attempt.ResultPayload.GetValueOrDefault("payload") as JsonObject;
        if (payload?["data"] is not JsonObject data || data["result"] is not JsonObject result ||
            result["items"] is not JsonArray items)
            yield break;

        if (attempt.Scope == AgentMailboxEmailTools.Scope)
        {
            foreach (var item in items.OfType<JsonObject>())
            {
                if (SharedAgentChatTurn.ReadText(item["recordType"]) != AgentMailboxEmailTools.DraftRecordType ||
                    !Guid.TryParse(SharedAgentChatTurn.ReadText(item["recordId"]), out var id) || id == Guid.Empty ||
                    item["recordVersion"] is not JsonValue version || !version.TryGetValue<int>(out var value) || value <= 0)
                    continue;

                var subject = SharedAgentChatTurn.ReadText(item["subject"]);
                var body = SharedAgentChatTurn.ReadText(item["body"]);
                var preview = new JsonObject
                {
                    ["sender"] = item["senderEmail"]?.DeepClone(),
                    ["recipient"] = item["recipient"]?.DeepClone(),
                    ["status"] = item["status"]?.DeepClone()
                };
                yield return new(CompanySharedAgentChatService.ChatId("chat-mailbox-draft", reply.CompanyId, reply.Id, id),
                    attempt.AgentId, attempt.Scope, AgentMailboxEmailTools.DraftRecordType, request, [id], reply.CreatedUtc, value,
                    subject, preview, body);
            }
            yield break;
        }

        var records = items.OfType<JsonObject>().Select(item =>
            (Type: SharedAgentChatTurn.ReadText(item["recordType"]),
             Id: Guid.TryParse(SharedAgentChatTurn.ReadText(item["recordId"]), out var id) ? id : Guid.Empty,
             Reference: SharedAgentChatTurn.ReadText(item["reference"])))
            .Where(item => !string.IsNullOrWhiteSpace(item.Type) && item.Id != Guid.Empty)
            .GroupBy(item => item.Type!, StringComparer.OrdinalIgnoreCase);
        foreach (var group in records)
        {
            var ordered = group.DistinctBy(item => item.Id).ToArray();
            yield return new(CompanySharedAgentChatService.ChatId($"chat-record-set:{group.Key}", reply.CompanyId, reply.Id, attempt.Id),
                attempt.AgentId, attempt.Scope, group.Key, request, ordered.Select(item => item.Id).ToArray(), reply.CreatedUtc,
                References: ordered.Length <= 20 ? ordered.Select(item => item.Reference).ToArray() : null,
                InvoiceDrafts: attempt.Scope == "finance" && group.Key == "invoice"
                    ? SharedAgentChatInvoiceDraftEvidence.ReadRetainedDrafts(reply, attempt, data) : null,
                SupplierBillPreparation: attempt.ToolName == SupplierBillAccountingAgentToolIds.PrepareAccounting && group.Key == "bill"
                    ? (result["submission"] as JsonObject)?.DeepClone().AsObject() : null,
                CustomerInvoiceWorkflow: CustomerInvoiceWorkflowAgentTools.Contains(attempt.ToolName)
                    ? SharedAgentChatTools.RetainCustomerInvoiceWorkflow(result) : null,
                SupplierBillPaymentProposal: attempt.ToolName == SupplierBillAccountingAgentToolIds.ReadPostingState && group.Key == "bill"
                    ? (result["paymentProposalReadiness"]?["submission"] as JsonObject)?.DeepClone().AsObject() : null);
        }
    }
}
