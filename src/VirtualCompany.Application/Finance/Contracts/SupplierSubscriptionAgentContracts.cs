using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Application.Finance;

public static class SupplierSubscriptionAgentToolIds
{
    public const string ListAgreements = "finance.subscriptions.list_agreements";
    public const string ReadAgreement = "finance.subscriptions.read_agreement";
    public const string ListDiscovery = "finance.subscriptions.list_discovery";
    public const string ReadDiscovery = "finance.subscriptions.read_discovery";
    public const string ReadBillMatch = "finance.subscriptions.read_bill_match";
    public const string ReviewCostChanges = "finance.subscriptions.review_cost_changes";
    public const string PreviewChange = "finance.subscriptions.preview_change";
    public const string ForecastCharges = "finance.subscriptions.forecast_charges";
    public const string ConfirmBillMatch = "finance.subscriptions.confirm_bill_match";
    public const string LinkReceipt = "finance.subscriptions.link_receipt";

    public static IReadOnlyList<string> Reads { get; } =
        [ListAgreements, ReadAgreement, ListDiscovery, ReadDiscovery, ReadBillMatch, ReviewCostChanges, ForecastCharges];
    public static IReadOnlyList<string> Recommendations { get; } = [PreviewChange];
    public static IReadOnlyList<string> Commands { get; } = [ConfirmBillMatch, LinkReceipt];
    public static bool Contains(string tool) => Reads.Contains(tool) || Recommendations.Contains(tool) || Commands.Contains(tool);
    public static ToolActionType ActionFor(string tool) => tool == PreviewChange ? ToolActionType.Recommend :
        Commands.Contains(tool) ? ToolActionType.Execute : ToolActionType.Read;

    public static JsonObject InputSchema(string tool)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        void Field(string name, string shape, bool optional = false)
        {
            properties[name] = JsonNode.Parse(shape);
            if (!optional) required.Add(name);
        }

        const string agreement = """{"type":"string","format":"uuid","x-chat-record-type":"supplier_subscription"}""";
        const string date = """{"type":"string","format":"date"}""";
        const string currency = """{"type":"string","pattern":"^[A-Z]{3}$","minLength":3,"maxLength":3}""";
        switch (tool)
        {
            case ListAgreements or ListDiscovery:
                Field("status", """{"type":"string","minLength":1,"maxLength":32}""", true);
                Field("search", """{"type":"string","minLength":1,"maxLength":120}""", true);
                break;
            case ReadAgreement:
                Field("subscriptionId", agreement);
                break;
            case ReadDiscovery:
                Field("proposalId", """{"type":"string","format":"uuid","x-chat-record-type":"supplier_subscription_proposal"}""");
                break;
            case ReadBillMatch:
                Field("billId", """{"type":"string","format":"uuid","x-chat-record-type":"bill"}""");
                Field("subscriptionId", agreement, true);
                break;
            case ConfirmBillMatch or LinkReceipt:
                Field("billId", """{"type":"string","format":"uuid","x-chat-record-type":"bill"}""");
                Field("subscriptionId", agreement);
                Field("expectedEvidenceHash", """{"type":"string","minLength":64,"maxLength":64,"pattern":"^[a-f0-9]{64}$"}""");
                if (tool == ConfirmBillMatch)
                    Field("matchId", """{"type":"string","format":"uuid","x-chat-record-type":"supplier_subscription_match"}""");
                else
                    Field("documentId", """{"type":"string","format":"uuid","x-chat-record-type":"supplier_receipt_document"}""");
                break;
            case ReviewCostChanges:
                Field("subscriptionId", agreement, true);
                Field("from", date, true);
                Field("to", date, true);
                break;
            case PreviewChange:
                Field("subscriptionId", agreement);
                Field("expectedUpdatedUtc", """{"type":"string","format":"date-time"}""");
                Field("action", """{"type":"string","enum":["activate","pause","resume","cancel","amend_terms"]}""");
                Field("reason", """{"type":"string","minLength":1,"maxLength":500}""");
                Field("terms", """
                    {"type":"object","additionalProperties":false,"properties":{
                     "expectedAmount":{"type":"number","exclusiveMinimum":0},"amountTolerance":{"type":"number","minimum":0},
                     "cadence":{"type":"string","enum":["monthly","quarterly","yearly"]},
                     "billingDay":{"type":"integer","minimum":1,"maximum":31},"nextExpectedBillDate":{"type":"string","format":"date"},
                     "endDate":{"type":"string","format":"date"},"dateToleranceDays":{"type":"integer","minimum":0,"maximum":90},
                     "noticePeriodDays":{"type":"integer","minimum":0,"maximum":730},"autoRenews":{"type":"boolean"}
                    }}
                    """, true);
                break;
            case ForecastCharges:
                Field("asOfDate", date, true);
                Field("horizonDays", """{"type":"integer","minimum":1,"maximum":30}""", true);
                Field("currency", currency, true);
                Field("subscriptionId", agreement, true);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(tool));
        }
        return new() { ["type"] = "object", ["additionalProperties"] = false, ["properties"] = properties, ["required"] = required };
    }
}

public interface IFinanceSubscriptionAgentService
{
    Task<InternalToolExecutionResponse> ExecuteAsync(InternalToolExecutionRequest request, CancellationToken cancellationToken);
    Task<SupplierSubscriptionChargeProjection> ProjectExpectedChargesAsync(FinanceOperationalReportDto baseline,
        Guid? subscriptionId, CancellationToken cancellationToken);
}

public sealed record SupplierSubscriptionChargeProjection(IReadOnlyList<SupplierSubscriptionExpectedCharge> Items,
    bool IsTruncated, bool HistoricalCutoff, int UncertainMatchCount, int AlreadyRecordedCount, string Assumptions);

public sealed record SupplierSubscriptionExpectedCharge(Guid SubscriptionId, string Agreement, string Supplier,
    DateOnly ExpectedDate, decimal Amount, string Currency, DateTime SourceUpdatedUtc, string Path);
