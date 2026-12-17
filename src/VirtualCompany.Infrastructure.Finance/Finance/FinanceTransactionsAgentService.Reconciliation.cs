using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class FinanceTransactionsAgentService
{
    private async Task<InternalToolExecutionResponse> PreviewAsync(InternalToolExecutionRequest request, Guid actor, CancellationToken ct)
    {
        var command = ReadGraph(request, actor, null);
        var preview = await reconciliation.PreviewGroupAsync(command, ct);
        var canPropose = preview.IsBalanced && preview.MeetsRecommendationThreshold;
        var result = new
        {
            preview.EvidenceHash, preview.RuleVersion, command.Currency, preview.ExpectedBankTotal, preview.AllocatedAmount,
            preview.FeeAmount, preview.RoundingAmount, preview.ResidualAmount, preview.Variance, preview.ConfidenceScore,
            preview.Cardinality, preview.IsBalanced, preview.RequiresApproval, CanPropose = canPropose,
            Reason = !preview.IsBalanced ? AdvancedReconciliationReasonCodes.UnbalancedGroup :
                !preview.MeetsRecommendationThreshold ? "finance_reconciliation_confidence_low" : null,
            Items = preview.Nodes.Where(node => node.RecordId.HasValue)
                .Select(node => RecordSource(request.CompanyId, node.NodeType, node.RecordId!.Value)).ToArray(),
            Path = ReconciliationPath(request.CompanyId)
        };
        return canPropose
            ? Success(result, "The reconciliation proposal balances under the current rule. Review the split and any adjustment before saving it.",
                "Avstämningsförslaget balanserar enligt den aktuella regeln. Granska fördelningen och eventuella justeringar innan du sparar det.")
            : Success(result, "The proposal needs more evidence or a corrected split. The open transactions remain in reconciliation.",
                "Förslaget behöver mer underlag eller en korrigerad fördelning. De öppna transaktionerna ligger kvar för avstämning.");
    }

    private async Task<InternalToolExecutionResponse> ProposeAsync(InternalToolExecutionRequest request, Guid actor, CancellationToken ct)
    {
        var hash = RequiredText(request.Payload, "expectedEvidenceHash", 64);
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) throw new ArgumentException("expectedEvidenceHash");
        var command = ReadGraph(request, actor, hash);
        var saved = await reconciliationCommands.CreateGroupAsync(command, ct);
        return Success(GroupResult(request.CompanyId, saved),
            "The grouped match is saved in reconciliation for a Finance decision.",
            "Gruppmatchningen är sparad i avstämningen för ett ekonomibeslut.");
    }

    private async Task<InternalToolExecutionResponse> ApplyAsync(InternalToolExecutionRequest request, Guid reviewer, CancellationToken ct)
    {
        var groupId = Id(request.Payload, "groupId");
        var version = RequiredLong(request.Payload, "expectedVersion");
        var rule = checked((int)RequiredLong(request.Payload, "expectedRuleVersion", int.MaxValue));
        var reason = RequiredText(request.Payload, "reason", 500);
        var current = await reconciliation.GetAsync(new(request.CompanyId, groupId), ct) ?? throw new KeyNotFoundException();
        var replay = await HasReceiptAsync(request, reviewer, AuditEventActions.AccountingBankReconciliationReviewed,
            "advanced_reconciliation_group", groupId, values => values.GetValueOrDefault("action") == "accepted", ct);
        if (replay)
            return Success(GroupResult(request.CompanyId, current, true), "This approved match was already applied.",
                "Den godkända matchningen har redan tillämpats.");
        if (!AdvancedReconciliationGroupStatuses.IsActionable(current.Summary.Status) || current.Summary.IsStale ||
            current.Summary.Version != version || current.Summary.RuleVersion != rule)
            return Stale(AdvancedReconciliationReasonCodes.GroupVersionConflict);
        var applied = await reconciliationCommands.AcceptAsync(new(request.CompanyId, groupId, version, rule,
            reason, reviewer, OperationOrigin(request)), ct);
        return Success(GroupResult(request.CompanyId, applied),
            "The approved group was applied. Remaining items stay in the reconciliation workspace.",
            "Den godkända gruppen har tillämpats. Återstående poster ligger kvar i avstämningsvyn.");
    }

    private static object GroupResult(Guid company, AdvancedReconciliationGroupDetailDto group, bool replayed = false) => new
    {
        Group = group.Summary,
        group.AllocatedAmount, group.FeeAmount, group.RoundingAmount, group.ResidualAmount, group.Variance, group.IsBalanced,
        LedgerEntryIds = group.Results.SelectMany(result => result.LedgerEntryIds).Distinct().Take(50).ToArray(),
        Replayed = replayed, Path = ReconciliationPath(company, group.Summary.Id), ReconciliationPath = ReconciliationPath(company),
        Items = new[] { Source(FinancePlanningReferenceTypes.ReconciliationGroup, group.Summary.Id, ReconciliationPath(company, group.Summary.Id)) }
            .Concat(group.Nodes.Where(node => node.RecordId.HasValue).Select(node => RecordSource(company, node.NodeType, node.RecordId!.Value))).ToArray()
    };

    private static object RecordSource(Guid company, string type, Guid id) => Source(type, id, type switch
    {
        AdvancedReconciliationNodeTypes.BankTransaction => BankPath(company, id),
        AdvancedReconciliationNodeTypes.Payment => $"/finance/payments/{id:D}?companyId={company:D}",
        AdvancedReconciliationNodeTypes.Invoice => $"/finance/invoices/{id:D}?companyId={company:D}",
        AdvancedReconciliationNodeTypes.Bill => $"/finance/supplier-bills/{id:D}?companyId={company:D}",
        _ => ReconciliationPath(company)
    });

    private static CreateAdvancedReconciliationGroupCommand ReadGraph(InternalToolExecutionRequest request, Guid actor, string? evidenceHash)
    {
        var payload = request.Payload;
        var nodes = ReadObjects(payload, "nodes", FinanceTransactionsAgentToolIds.MaximumNodes);
        var edges = ReadObjects(payload, "edges", FinanceTransactionsAgentToolIds.MaximumEdges);
        var references = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var sourceRecords = new HashSet<(string Type, Guid Id)>();
        var graphNodes = new List<AdvancedReconciliationNodeInputDto>(nodes.Count);
        for (var index = 0; index < nodes.Count; index++)
        {
            var input = Fields(nodes[index]);
            var key = RequiredText(input, "key", 64);
            var type = RequiredText(input, "type", 40);
            if (!AdvancedReconciliationNodeTypes.AllowedValues.Contains(type)) throw new ArgumentException("type");
            var nodeId = StableGraphId(request, $"node:{key}");
            if (!references.TryAdd(key, nodeId)) throw new ArgumentException("key");
            if (AdvancedReconciliationNodeTypes.IsRecordBacked(type))
            {
                var recordId = Id(input, "recordId");
                if (!sourceRecords.Add((type, recordId))) throw new ArgumentException("recordId");
                graphNodes.Add(new(nodeId, type, recordId, Sequence: index));
            }
            else
            {
                if (input.ContainsKey("recordId")) throw new ArgumentException("recordId");
                graphNodes.Add(new(nodeId, type, null, AdjustmentKind: OptionalText(input, "adjustmentKind", 64),
                    DebitAmount: Amount(input, "debitAmount", 0m), CreditAmount: Amount(input, "creditAmount", 0m),
                    Label: OptionalText(input, "label", 160), Sequence: index));
            }
        }

        var graphEdges = new List<AdvancedReconciliationEdgeInputDto>(edges.Count);
        for (var index = 0; index < edges.Count; index++)
        {
            var input = Fields(edges[index]);
            var from = RequiredText(input, "from", 64);
            var to = RequiredText(input, "to", 64);
            var type = RequiredText(input, "type", 40);
            if (!references.TryGetValue(from, out var source) || !references.TryGetValue(to, out var target) ||
                !AdvancedReconciliationEdgeTypes.AllowedValues.Contains(type))
                throw new ArgumentException("edges");
            graphEdges.Add(new(StableGraphId(request, $"edge:{index}"), source, target, type, Amount(input, "amount", null)));
        }

        var currency = RequiredText(payload, "currency", 3);
        if (currency.Length != 3 || !currency.All(char.IsAsciiLetter)) throw new ArgumentException("currency");
        return new(request.CompanyId, RequiredText(payload, "reference", 160), RequiredText(payload, "counterparty", 160),
            currency.ToUpperInvariant(), null, null, graphNodes, graphEdges, actor,
            evidenceHash is null ? request.CorrelationId : OperationOrigin(request),
            evidenceHash is null ? null : OperationOrigin(request), evidenceHash);
    }

    private static Guid StableGraphId(InternalToolExecutionRequest request, string key) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{request.CompanyId:N}|{request.ExecutionId:N}|{key}")).AsSpan(0, 16));

    private static IReadOnlyList<JsonObject> ReadObjects(IReadOnlyDictionary<string, JsonNode?> payload, string key, int max)
    {
        if (payload.GetValueOrDefault(key) is not JsonArray collection || collection.Count < 1 || collection.Count > max ||
            collection.Any(item => item is not JsonObject)) throw new ArgumentException(key);
        return collection.Cast<JsonObject>().ToArray();
    }

    private static IReadOnlyDictionary<string, JsonNode?> Fields(JsonObject item) =>
        item.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    private static Guid Id(IReadOnlyDictionary<string, JsonNode?> payload, string key) =>
        payload.GetValueOrDefault(key) is JsonValue value &&
        (value.TryGetValue<Guid>(out var id) || value.TryGetValue<string>(out var text) && Guid.TryParse(text, out id)) &&
        id != Guid.Empty ? id : throw new ArgumentException(key);

    private static string RequiredText(IReadOnlyDictionary<string, JsonNode?> payload, string key, int max) =>
        OptionalText(payload, key, max) ?? throw new ArgumentException(key);

    private static string? OptionalText(IReadOnlyDictionary<string, JsonNode?> payload, string key, int max)
    {
        var item = payload.GetValueOrDefault(key);
        if (item is null) return null;
        return item is JsonValue value && value.TryGetValue<string>(out var text) &&
            !string.IsNullOrWhiteSpace(text) && text.Trim().Length <= max ? text.Trim() : throw new ArgumentException(key);
    }

    private static long RequiredLong(IReadOnlyDictionary<string, JsonNode?> payload, string key, long max = long.MaxValue) =>
        payload.GetValueOrDefault(key)?.Deserialize<long>(Json) is long value && value >= 1 && value <= max
            ? value : throw new ArgumentException(key);

    private static int OptionalInt(IReadOnlyDictionary<string, JsonNode?> payload, string key, int fallback, int min, int max)
    {
        var value = payload.GetValueOrDefault(key)?.Deserialize<int>(Json) ?? fallback;
        return value >= min && value <= max ? value : throw new ArgumentException(key);
    }

    private static decimal Amount(IReadOnlyDictionary<string, JsonNode?> payload, string key, decimal? fallback)
    {
        var value = payload.GetValueOrDefault(key)?.Deserialize<decimal>(Json) ?? fallback ?? throw new ArgumentException(key);
        return (fallback.HasValue ? value >= 0m : value > 0m) && value <= 1_000_000_000_000m
            ? value : throw new ArgumentException(key);
    }
}
