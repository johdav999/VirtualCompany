using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class FinancePaymentsAgentService(
    IPaymentBatchService batches, IPaymentBatchExecutionService executions) : IFinancePaymentsAgentService
{
    public async Task<InternalToolExecutionResponse> ExecuteAsync(InternalToolExecutionRequest request,
        CancellationToken cancellationToken)
    {
        var tool = request.ToolName;
        var swedish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv";
        string Text(string en, string sv) => swedish ? sv : en;
        var metadata = new Dictionary<string, JsonNode?> { ["source"] = "finance_payment_batches" };
        InternalToolExecutionResponse Success(string message, JsonObject result) =>
            InternalToolExecutionResponse.Succeeded(message, new() { ["result"] = result }, metadata);
        InternalToolExecutionResponse Blocked(string code, JsonObject? result = null) =>
            InternalToolExecutionResponse.Failed("blocked", code, PaymentMessage(code, swedish),
                result is null ? null : new() { ["result"] = result }, metadata);

        var action = FinancePaymentsAgentTools.Reads.Contains(tool) ? ToolActionType.Read :
            FinancePaymentsAgentTools.Recommendations.Contains(tool) ? ToolActionType.Recommend : ToolActionType.Execute;
        if (!FinancePaymentsAgentTools.Contains(tool) || request.ActionKind != action || request.Scope != "finance")
            return Blocked("finance_payment_action_unavailable");
        if (action == ToolActionType.Execute && (request.ActorUserId.GetValueOrDefault() == Guid.Empty ||
            request.ApprovedRequestId.GetValueOrDefault() == Guid.Empty))
            return Blocked("finance_payment_agent_approval_required");

        var companyId = request.CompanyId;
        var batchId = ReadGuid(request.Payload.GetValueOrDefault("batchId"));
        var bankId = ReadGuid(request.Payload.GetValueOrDefault("bankTransactionId"));
        var reviewHash = ReadText(request.Payload.GetValueOrDefault("expectedReviewHash"));
        var actorId = request.ActorUserId.GetValueOrDefault();
        var approvalId = request.ApprovedRequestId.GetValueOrDefault();
        var path = BatchPath(companyId, batchId);
        try
        {
            if (tool == FinancePaymentsAgentTools.ListBatches)
            {
                path = BatchPath(companyId, null);
                var limit = (int)Math.Clamp(ReadLong(request.Payload.GetValueOrDefault("limit")) ?? 10L, 1, 20);
                var batchList = await batches.ListAsync(new(companyId, Limit: limit), cancellationToken);
                var obligations = await batches.ListEligibleObligationsAsync(new(companyId, limit), cancellationToken);
                var summaries = (await executions.ListAgentExecutionSummariesAsync(companyId,
                    batchList.Items.Select(item => item.Id).ToArray(), cancellationToken)).ToDictionary(item => item.BatchId);
                var items = new JsonArray(batchList.Items.Select(item =>
                {
                    var result = BatchSummary(companyId, item, swedish);
                    if (summaries.TryGetValue(item.Id, out var execution))
                        result["execution"] = new JsonObject
                        {
                            ["executionId"] = execution.ExecutionId, ["status"] = execution.Status,
                            ["reasonCode"] = execution.ReasonCode, ["providerAcceptedUtc"] = execution.ProviderAcceptedUtc,
                            ["providerCompletedUtc"] = execution.ProviderCompletedUtc, ["settledUtc"] = execution.SettledUtc,
                            ["explanation"] = PaymentMessage(execution.Status, swedish)
                        };
                    return result;
                }).ToArray());
                var candidates = new JsonArray(obligations.Select(item => new JsonObject
                {
                    ["recordType"] = item.ObligationType, ["recordId"] = item.SourceId.ToString("D"),
                    ["sourceId"] = item.SourceId, ["obligationType"] = item.ObligationType,
                    ["reference"] = item.SourceReference, ["beneficiaryName"] = item.BeneficiaryName,
                    ["amount"] = item.Amount, ["currency"] = item.Currency, ["dueDate"] = DateText(item.DueDate),
                    ["isEligible"] = item.IsEligible, ["reasonCode"] = item.ReasonCode,
                    ["explanation"] = item.IsEligible ? null : PaymentMessage(item.ReasonCode, swedish),
                    ["recommendedExecutionDate"] = DateText(item.RecommendedExecutionDate), ["path"] = path
                }).ToArray());
                return Success(Text("Payment batches and current obligations are available for review.",
                    "Betalningsbatchar och aktuella åtaganden är tillgängliga för granskning."),
                    new() { ["path"] = path, ["items"] = items, ["obligations"] = candidates });
            }

            if (tool is FinancePaymentsAgentTools.PreviewBatch or FinancePaymentsAgentTools.PrepareBatch)
            {
                if (!TryReadSelection(request.Payload, out var plannedDate, out var selection))
                    return Blocked("finance_payment_selection_required");
                if (tool == FinancePaymentsAgentTools.PreviewBatch)
                {
                    var review = await batches.PreviewAgentSelectionAsync(new(companyId, plannedDate, selection), cancellationToken);
                    return Success(review.ReviewHash is null
                        ? Text("Resolve the payment batch blockers before preparing it.", "Åtgärda hindren innan betalningsbatchen förbereds.")
                        : Text("The selected payment obligations passed the current checks.", "De valda betalningsåtagandena klarade de aktuella kontrollerna."),
                        SelectionResult(companyId, review, swedish));
                }

                var name = ReadText(request.Payload.GetValueOrDefault("name"));
                if (name is null || name.Length > 160 || !IsHash(reviewHash))
                    return Blocked(PaymentAgentReasonCodes.ReviewChanged);
                var prepared = await batches.PrepareAgentBatchAsync(new(companyId, name, plannedDate, selection,
                    reviewHash!, actorId, approvalId, request.CorrelationId), cancellationToken);
                return Success(Text("The payment batch was prepared and validated.",
                    "Betalningsbatchen har förberetts och validerats."),
                    await BatchResultAsync(companyId, prepared, swedish, null, cancellationToken));
            }

            if (batchId is not Guid exactBatchId)
                return Blocked(PaymentBatchReasonCodes.BatchNotFound);
            if (tool == FinancePaymentsAgentTools.ReadBatch)
            {
                var detail = await batches.GetAsync(new(companyId, exactBatchId), cancellationToken);
                if (detail is null)
                    return Blocked(PaymentBatchReasonCodes.BatchNotFound);
                return Success(Text("The current payment batch status is available.", "Betalningsbatchens aktuella status är tillgänglig."),
                    await BatchResultAsync(companyId, detail, swedish, bankId, cancellationToken));
            }

            if (!IsHash(reviewHash))
                return Blocked(PaymentAgentReasonCodes.ReviewChanged);
            if (tool == FinancePaymentsAgentTools.SubmitBatchReview)
            {
                if (ReadLong(request.Payload.GetValueOrDefault("expectedVersion")) is not long version || version < 1)
                    return Blocked(PaymentBatchReasonCodes.VersionConflict);
                var submitted = await batches.SubmitAsync(new(companyId, exactBatchId, version,
                    FinancePaymentsAgentTools.OperationKey(approvalId, "submit"), actorId, request.CorrelationId)
                {
                    ExpectedAgentReviewHash = reviewHash
                }, cancellationToken);
                return Success(Text("The validated payment batch was sent for its internal approval.",
                    "Den validerade betalningsbatchen har skickats för internt godkännande."),
                    await BatchResultAsync(companyId, submitted, swedish, null, cancellationToken));
            }

            if (ReadGuid(request.Payload.GetValueOrDefault("executionId")) is not Guid executionId || bankId is not Guid bankTransactionId ||
                ReadLong(request.Payload.GetValueOrDefault("expectedBankSourceVersion")) is not long bankVersion || bankVersion < 1 ||
                ReadLong(request.Payload.GetValueOrDefault("expectedExecutionVersion")) is not long executionVersion || executionVersion < 1)
                return Blocked(PaymentExecutionReasonCodes.SettlementEvidenceMissing);

            var execution = await executions.SettleAsync(new(companyId, executionId, executionVersion, bankTransactionId,
                bankVersion, FinancePaymentsAgentTools.OperationKey(approvalId, "settle"), actorId, request.CorrelationId)
            {
                ExpectedBatchId = exactBatchId,
                ExpectedAgentReviewHash = reviewHash,
                OriginatingApprovalId = approvalId
            }, cancellationToken);
            return Success(Text("The completed payment was matched to the booked bank transaction.",
                "Den genomförda betalningen har matchats mot den bokförda banktransaktionen."),
                new() { ["batchId"] = exactBatchId, ["path"] = path, ["execution"] = ExecutionResult(companyId, execution, swedish),
                    ["items"] = new JsonArray(RecordLink("payment_batch", exactBatchId, execution.BatchReference, path)) });
        }
        catch (PaymentBatchException exception)
        {
            return Blocked(exception.ReasonCode, new() { ["path"] = path, ["currentVersion"] = exception.CurrentVersion });
        }
        catch (PaymentExecutionException exception)
        {
            return Blocked(exception.ReasonCode, new() { ["path"] = path, ["currentVersion"] = exception.CurrentVersion });
        }
        catch (AccountingPostingException exception)
        {
            return Blocked(exception.ReasonCode, new() { ["path"] = path });
        }
        catch (TestCompanyException exception)
        {
            return Blocked(exception.Code, new() { ["path"] = path });
        }
        catch (FinanceValidationException)
        {
            return Blocked(PaymentExecutionReasonCodes.SettlementMismatch, new() { ["path"] = path });
        }
        catch (DbUpdateException)
        {
            return Blocked(PaymentAgentReasonCodes.ReviewChanged, new() { ["path"] = path });
        }
    }

    private async Task<JsonObject> BatchResultAsync(Guid companyId, PaymentBatchDetailDto detail, bool swedish,
        Guid? bankTransactionId, CancellationToken cancellationToken)
    {
        var id = detail.Summary.Id;
        var result = BatchSummary(companyId, detail.Summary, swedish);
        var payment = await executions.GetForBatchAsync(new(companyId, id), cancellationToken);
        var readiness = payment is null && detail.Summary.Status is not (PaymentBatchStatuses.Cancelled or PaymentBatchStatuses.Rejected)
            ? await batches.ReviewAgentSubmissionAsync(new(companyId, id), cancellationToken)
            : new PaymentBatchAgentSubmissionReview(detail.Summary.Version, null, []);
        result["obligations"] = new JsonArray(detail.Obligations.Take(FinancePaymentsAgentTools.MaximumObligations).Select(item => new JsonObject
        {
            ["obligationType"] = item.ObligationType, ["sourceId"] = item.SourceId, ["reference"] = item.SourceReference,
            ["beneficiaryName"] = item.BeneficiaryName, ["amount"] = item.Amount, ["currency"] = item.Currency,
            ["dueDate"] = DateText(item.DueDate)
        }).ToArray());
        result["reviewHash"] = readiness.ReviewHash;
        result["submission"] = readiness.ReviewHash is { } hash
            ? new JsonObject { ["batchId"] = id, ["expectedVersion"] = readiness.BatchVersion, ["expectedReviewHash"] = hash }
            : null;
        result["issues"] = IssueResults(readiness.Issues, swedish);
        result["approvalId"] = detail.Approval?.ApprovalRequestId;
        result["approvalStatus"] = detail.Approval?.Status;
        result["approvalPath"] = detail.Approval is { } approval
            ? $"/approvals?companyId={companyId:D}&approvalId={approval.ApprovalRequestId:D}" : null;
        result["validationStatus"] = detail.Validation is null ? null : detail.Validation.IsValid ? "valid" : "blocked";
        result["execution"] = payment is null ? null : ExecutionResult(companyId, payment, swedish);
        if (payment is not null && bankTransactionId is Guid bankId)
        {
            var match = await executions.ReviewAgentSettlementAsync(companyId, id, payment.Id, bankId, cancellationToken);
            result["settlementMatch"] = new JsonObject
            {
                ["batchId"] = match.BatchId, ["executionId"] = match.ExecutionId, ["expectedExecutionVersion"] = match.ExecutionVersion,
                ["bankTransactionId"] = match.BankTransactionId, ["expectedBankSourceVersion"] = match.BankSourceVersion,
                ["amount"] = match.Amount, ["currency"] = match.Currency, ["bookedUtc"] = match.BookedUtc,
                ["expectedReviewHash"] = match.ReviewHash, ["reasonCode"] = match.ReasonCode,
                ["explanation"] = match.ReasonCode is { } reason ? PaymentMessage(reason, swedish) : null,
                ["path"] = match.BankSourceVersion.HasValue ? BankPath(companyId, bankId) : BatchPath(companyId, id)
            };
        }
        result["items"] = new JsonArray(RecordLink("payment_batch", id, detail.Summary.Reference, BatchPath(companyId, id)));
        return result;
    }

    private static JsonObject ExecutionResult(Guid companyId, PaymentBatchExecutionDto payment, bool swedish) => new()
    {
        ["executionId"] = payment.Id, ["batchId"] = payment.BatchId, ["version"] = payment.Version, ["status"] = payment.Status,
        ["provider"] = payment.ProviderDisplayName, ["providerAcceptedUtc"] = payment.ProviderAcceptedUtc,
        ["providerCompletedUtc"] = payment.ProviderCompletedUtc, ["settledUtc"] = payment.SettledUtc,
        ["reasonCode"] = payment.ReasonCode, ["latestAttemptOutcome"] = payment.Attempts.FirstOrDefault()?.Outcome,
        ["explanation"] = PaymentMessage(payment.Status, swedish), ["path"] = BatchPath(companyId, payment.BatchId),
        ["needsReconciliation"] = payment.Status == PaymentExecutionStatuses.ReconciliationRequired,
        ["settlement"] = payment.Settlement is { } settled ? new JsonObject
        {
            ["settlementId"] = settled.Id, ["bankTransactionId"] = settled.BankTransactionId,
            ["amount"] = settled.Amount, ["currency"] = settled.Currency, ["settledUtc"] = settled.SettledUtc,
            ["paymentCount"] = settled.PaymentCount, ["allocationCount"] = settled.AllocationCount,
            ["path"] = BankPath(companyId, settled.BankTransactionId)
        } : null,
        ["instructions"] = new JsonArray(payment.Instructions.Take(FinancePaymentsAgentTools.MaximumObligations).Select(instruction =>
            new JsonObject
            {
                ["sequence"] = instruction.Sequence, ["amount"] = instruction.Amount, ["currency"] = instruction.Currency,
                ["beneficiaryName"] = instruction.BeneficiaryName, ["status"] = instruction.Status,
                ["reasonCode"] = instruction.ReasonCode, ["paymentId"] = instruction.PaymentId,
                ["paymentPath"] = instruction.PaymentId is Guid paymentId ? $"/finance/payments/{paymentId:D}?companyId={companyId:D}" : null
            }).ToArray())
    };

    private static JsonObject SelectionResult(Guid companyId, PaymentBatchAgentSelectionReview review, bool swedish)
    {
        var path = BatchPath(companyId, null);
        return new()
        {
            ["path"] = path, ["plannedExecutionDate"] = DateText(review.PlannedExecutionDate),
            ["recommendedExecutionDate"] = DateText(review.RecommendedExecutionDate), ["reviewHash"] = review.ReviewHash,
            ["isReady"] = review.ReviewHash is not null, ["totals"] = Totals(review.Totals), ["issues"] = IssueResults(review.Issues, swedish),
            ["obligations"] = new JsonArray(review.Obligations.Select(item => new JsonObject
            {
                ["recordType"] = item.ObligationType, ["recordId"] = item.SourceId.ToString("D"),
                ["sourceId"] = item.SourceId, ["obligationType"] = item.ObligationType, ["reference"] = item.Reference,
                ["beneficiaryName"] = item.BeneficiaryName, ["amount"] = item.Amount, ["currency"] = item.Currency,
                ["dueDate"] = DateText(item.DueDate), ["path"] = path
            }).ToArray())
        };
    }

    private static JsonObject BatchSummary(Guid companyId, PaymentBatchSummaryDto batch, bool swedish)
    {
        var path = BatchPath(companyId, batch.Id);
        var result = RecordLink("payment_batch", batch.Id, batch.Reference, path);
        result["batchId"] = batch.Id;
        result["name"] = batch.Name;
        result["status"] = batch.Status;
        result["explanation"] = PaymentMessage(batch.Status, swedish);
        result["version"] = batch.Version;
        result["plannedExecutionDate"] = DateText(batch.PlannedExecutionDate);
        result["obligationCount"] = batch.ObligationCount;
        result["totals"] = Totals(batch.Totals);
        return result;
    }

    private static JsonArray Totals(IEnumerable<PaymentBatchTotalDto> totals) =>
        new(totals.Select(item => new JsonObject { ["currency"] = item.Currency, ["amount"] = item.Amount,
            ["availableCash"] = item.AvailableCash, ["hasSufficientCash"] = item.HasSufficientCash }).ToArray());

    private static JsonArray IssueResults(IEnumerable<PaymentBatchAgentReviewIssue> issues, bool swedish) =>
        new(issues.Select(issue => new JsonObject { ["reasonCode"] = issue.ReasonCode, ["sourceId"] = issue.SourceId,
            ["currency"] = issue.Currency, ["explanation"] = PaymentMessage(issue.ReasonCode, swedish) }).ToArray());

    private static JsonObject RecordLink(string type, Guid id, string reference, string path) =>
        new() { ["recordType"] = type, ["recordId"] = id.ToString("D"), ["reference"] = reference, ["path"] = path };

    private static string BatchPath(Guid companyId, Guid? batchId) => batchId.HasValue
        ? $"/finance/payments/batches/{batchId:D}?companyId={companyId:D}"
        : $"/finance/payments/batches?companyId={companyId:D}";
    private static string BankPath(Guid companyId, Guid bankId) => $"/finance/accounting/reconciliation/{bankId:D}?companyId={companyId:D}";

    private static bool TryReadSelection(IReadOnlyDictionary<string, JsonNode?> payload,
        out DateOnly date, out IReadOnlyList<PaymentBatchAgentSelection> selection)
    {
        date = default;
        selection = [];
        if (!DateOnly.TryParseExact(ReadText(payload.GetValueOrDefault("plannedExecutionDate")), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out date) ||
            payload.GetValueOrDefault("obligations") is not JsonArray obligations ||
            obligations.Count is 0 or > FinancePaymentsAgentTools.MaximumObligations)
            return false;
        var chosen = new List<PaymentBatchAgentSelection>(obligations.Count);
        foreach (var node in obligations)
        {
            if (node is not JsonObject row || ReadGuid(row["sourceId"]) is not Guid sourceId ||
                ReadText(row["obligationType"]) is not { } type || !PaymentBatchObligationTypes.IsSupported(type))
                return false;
            chosen.Add(new(type, sourceId));
        }
        selection = chosen;
        return true;
    }

    private static Guid? ReadGuid(JsonNode? node)
    {
        if (node is not JsonValue value)
            return null;
        var parsed = value.TryGetValue<Guid>(out var id) || value.TryGetValue<string>(out var text) && Guid.TryParse(text, out id);
        return parsed && id != Guid.Empty ? id : null;
    }

    private static long? ReadLong(JsonNode? node) =>
        node is JsonValue value && (value.TryGetValue<long>(out var number) ||
            value.TryGetValue<string>(out var text) && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number))
                ? number : null;
    private static string? ReadText(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    private static string DateText(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
