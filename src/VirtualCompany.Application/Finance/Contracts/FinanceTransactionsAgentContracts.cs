using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Application.Finance;

public interface IFinanceTransactionsAgentService
{
    Task<InternalToolExecutionResponse> ExecuteAsync(InternalToolExecutionRequest request, CancellationToken cancellationToken);
}

public static class FinanceTransactionsAgentToolIds
{
    public const string ReviewImportRows = "finance.transactions.review_import_rows";
    public const string DecideImportConflict = "finance.transactions.decide_import_conflict";
    public const string PreviewReconciliation = "finance.transactions.preview_reconciliation";
    public const string ProposeReconciliation = "finance.transactions.propose_reconciliation";
    public const string ApplyReconciliation = "finance.transactions.apply_reconciliation";

    public const int MaximumNodes = 20;
    public const int MaximumEdges = 30;
    public static IReadOnlyList<string> Reads { get; } = [ReviewImportRows];
    public static IReadOnlyList<string> Recommendations { get; } = [PreviewReconciliation];
    public static IReadOnlyList<string> Commands { get; } =
        [DecideImportConflict, ProposeReconciliation, ApplyReconciliation];
    public static IReadOnlyList<string> All { get; } = [.. Reads, .. Recommendations, .. Commands];

    public static bool Contains(string? tool) => tool is not null && All.Contains(tool, StringComparer.Ordinal);

    public static ToolActionType ActionFor(string tool) => tool switch
    {
        ReviewImportRows => ToolActionType.Read,
        PreviewReconciliation => ToolActionType.Recommend,
        _ => ToolActionType.Execute
    };

    public static JsonObject InputSchema(string tool)
    {
        var (fields, required) = tool switch
        {
            ReviewImportRows => (new JsonObject { ["jobId"] = Id(), ["outcome"] = Text(40),
                ["skip"] = Integer(0, 100000), ["take"] = Integer(1, 50) }, new JsonArray("jobId")),
            DecideImportConflict => (new JsonObject { ["jobId"] = Id(), ["rowId"] = Id(), ["expectedVersion"] = Integer(1, long.MaxValue),
                ["decision"] = Choice("skip"), ["reason"] = Text(500) },
                new JsonArray("jobId", "rowId", "expectedVersion", "decision", "reason")),
            ApplyReconciliation => (new JsonObject { ["groupId"] = Id(), ["expectedVersion"] = Integer(1, long.MaxValue),
                ["expectedRuleVersion"] = Integer(1, int.MaxValue), ["reason"] = Text(500) },
                new JsonArray("groupId", "expectedVersion", "expectedRuleVersion", "reason")),
            PreviewReconciliation or ProposeReconciliation => GraphSchema(tool == ProposeReconciliation),
            _ => throw new ArgumentOutOfRangeException(nameof(tool))
        };
        return Object(fields, required);
    }

    private static (JsonObject, JsonArray) GraphSchema(bool reviewed)
    {
        var fields = new JsonObject
        {
            ["reference"] = Text(160),
            ["counterparty"] = Text(160),
            ["currency"] = new JsonObject { ["type"] = "string", ["pattern"] = "^[A-Za-z]{3}$" },
            ["nodes"] = Array(MaximumNodes, Object(new JsonObject
            {
                ["key"] = Text(64),
                ["type"] = Choice("bank_transaction", "payment", "invoice", "bill", "adjustment", "residual"),
                ["recordId"] = Id(),
                ["adjustmentKind"] = Text(64),
                ["debitAmount"] = Amount(0m),
                ["creditAmount"] = Amount(0m),
                ["label"] = Text(160)
            }, new JsonArray("key", "type"))),
            ["edges"] = Array(MaximumEdges, Object(new JsonObject
            {
                ["from"] = Text(64),
                ["to"] = Text(64),
                ["type"] = Choice("bank_payment", "payment_document", "bank_adjustment"),
                ["amount"] = Amount(0.01m)
            }, new JsonArray("from", "to", "type", "amount")))
        };
        var required = new JsonArray("reference", "counterparty", "currency", "nodes", "edges");
        if (reviewed)
        {
            fields["expectedEvidenceHash"] = new JsonObject { ["type"] = "string", ["pattern"] = "^[A-Fa-f0-9]{64}$" };
            required.Add("expectedEvidenceHash");
        }
        return (fields, required);
    }

    private static JsonObject Object(JsonObject properties, JsonArray required) => new()
    {
        ["type"] = "object", ["additionalProperties"] = false, ["properties"] = properties, ["required"] = required
    };
    private static JsonObject Array(int limit, JsonObject items) => new()
    {
        ["type"] = "array", ["minItems"] = 1, ["maxItems"] = limit, ["items"] = items
    };
    private static JsonObject Id() => new() { ["type"] = "string", ["format"] = "uuid" };
    private static JsonObject Amount(decimal minimum) => new() { ["type"] = "number", ["minimum"] = minimum };
    private static JsonObject Integer(long minimum, long maximum) => new() { ["type"] = "integer", ["minimum"] = minimum, ["maximum"] = maximum };
    private static JsonObject Text(int maximum) => new() { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = maximum };
    private static JsonObject Choice(params string[] values) => new()
    {
        ["type"] = "string", ["enum"] = new JsonArray(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray())
    };
}
