using System.Text.Json.Nodes;
using VirtualCompany.Application.Agents;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Application.Finance;

public static class FinancePaymentsAgentTools
{
    public const string ListBatches = "finance.payments.list_batches";
    public const string ReadBatch = "finance.payments.read_batch";
    public const string PreviewBatch = "finance.payments.preview_batch";
    public const string PrepareBatch = "finance.payments.prepare_batch";
    public const string SubmitBatchReview = "finance.payments.submit_batch_review";
    public const string MatchConfirmedSettlement = "finance.payments.match_confirmed_settlement";
    public const int MaximumObligations = 20;

    public static IReadOnlySet<string> Reads { get; } = new HashSet<string>(StringComparer.Ordinal)
        { ListBatches, ReadBatch };
    public static IReadOnlySet<string> Recommendations { get; } = new HashSet<string>(StringComparer.Ordinal)
        { PreviewBatch };
    public static IReadOnlySet<string> Commands { get; } = new HashSet<string>(StringComparer.Ordinal)
        { PrepareBatch, SubmitBatchReview, MatchConfirmedSettlement };

    public static bool Contains(string tool) =>
        Reads.Contains(tool) || Recommendations.Contains(tool) || Commands.Contains(tool);

    public static string OperationKey(Guid approvalId, string phase) => $"agent-payment-batch:{approvalId:N}:{phase}";

    public static JsonObject InputSchema(string tool)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        void Required(string name, JsonObject shape)
        {
            properties[name] = shape;
            required.Add(name);
        }

        JsonObject Id() => new() { ["type"] = "string", ["format"] = "uuid" };
        JsonObject Version(int minimum = 0) => new() { ["type"] = "integer", ["minimum"] = minimum };
        JsonObject Hash() => new() { ["type"] = "string", ["minLength"] = 64, ["maxLength"] = 64 };
        if (tool == ListBatches)
            properties["limit"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 20 };
        if (tool is ReadBatch or SubmitBatchReview or MatchConfirmedSettlement)
            Required("batchId", Id());
        if (tool == ReadBatch)
            properties["bankTransactionId"] = Id();
        if (tool is PreviewBatch or PrepareBatch)
        {
            Required("plannedExecutionDate", new() { ["type"] = "string", ["format"] = "date" });
            Required("obligations", new()
            {
                ["type"] = "array", ["minItems"] = 1, ["maxItems"] = MaximumObligations,
                ["items"] = new JsonObject
                {
                    ["type"] = "object", ["additionalProperties"] = false,
                    ["properties"] = new JsonObject
                    {
                        ["sourceId"] = Id(),
                        ["obligationType"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["enum"] = new JsonArray(PaymentBatchObligationTypes.SupplierPaymentProposal,
                                PaymentBatchObligationTypes.CustomerRefund)
                        }
                    },
                    ["required"] = new JsonArray("obligationType", "sourceId")
                }
            });
        }
        if (tool == PrepareBatch)
            Required("name", new() { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 160 });
        if (Commands.Contains(tool))
            Required("expectedReviewHash", Hash());
        if (tool == SubmitBatchReview)
            Required("expectedVersion", Version(1));
        if (tool == MatchConfirmedSettlement)
        {
            Required("executionId", Id());
            Required("expectedExecutionVersion", Version(1));
            Required("bankTransactionId", Id());
            Required("expectedBankSourceVersion", Version(1));
        }

        return new() { ["type"] = "object", ["additionalProperties"] = false, ["properties"] = properties, ["required"] = required };
    }
}

public interface IFinancePaymentsAgentService
{
    Task<InternalToolExecutionResponse> ExecuteAsync(InternalToolExecutionRequest request, CancellationToken cancellationToken);
}

public sealed record PaymentBatchAgentSelection(string ObligationType, Guid SourceId);
public sealed record PreviewPaymentBatchAgentSelectionQuery(Guid CompanyId, DateOnly PlannedExecutionDate,
    IReadOnlyList<PaymentBatchAgentSelection> Obligations);
public sealed record PreparePaymentBatchAgentCommand(Guid CompanyId, string Name, DateOnly PlannedExecutionDate,
    IReadOnlyList<PaymentBatchAgentSelection> Obligations, string ExpectedReviewHash, Guid ActorUserId,
    Guid OriginatingApprovalId, string? CorrelationId);
public sealed record PaymentBatchAgentReviewIssue(string ReasonCode, Guid? SourceId = null, string? Currency = null);
public sealed record PaymentBatchAgentReviewObligation(string ObligationType, Guid SourceId, string Reference,
    string BeneficiaryName, decimal Amount, string Currency, DateOnly DueDate);
public sealed record PaymentBatchAgentSelectionReview(DateOnly PlannedExecutionDate, DateOnly RecommendedExecutionDate,
    string? ReviewHash, IReadOnlyList<PaymentBatchAgentReviewObligation> Obligations,
    IReadOnlyList<PaymentBatchTotalDto> Totals, IReadOnlyList<PaymentBatchAgentReviewIssue> Issues);
public sealed record PaymentBatchAgentSubmissionReview(long BatchVersion, string? ReviewHash,
    IReadOnlyList<PaymentBatchAgentReviewIssue> Issues);

public sealed record PaymentBatchAgentSettlementReview(Guid BatchId, Guid ExecutionId, long ExecutionVersion,
    Guid BankTransactionId, long? BankSourceVersion, decimal? Amount, string? Currency, DateTime? BookedUtc, string? ReviewHash, string? ReasonCode);
public sealed record PaymentBatchAgentExecutionSummary(Guid BatchId, Guid ExecutionId, string Status, string? ReasonCode,
    DateTime? ProviderAcceptedUtc, DateTime? ProviderCompletedUtc, DateTime? SettledUtc);

public static class PaymentAgentReasonCodes
{
    public const string ReviewChanged = "payment_agent_review_changed";
    public const string ExactBankReferenceRequired = "payment_agent_exact_bank_reference_required";
    public const string BankRowAlreadyMatched = "payment_agent_bank_row_already_matched";
    public const string BankRowNotBooked = "payment_agent_bank_row_not_booked";
}
