using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Finance;

internal sealed partial class PaymentBatchService
{
    public async Task<PaymentBatchAgentSelectionReview> PreviewAgentSelectionAsync(
        PreviewPaymentBatchAgentSelectionQuery query, CancellationToken cancellationToken)
    {
        EnsureTenant(query.CompanyId);
        var selection = NormalizeAgentSelection(query.Obligations);
        var issues = new List<PaymentBatchAgentReviewIssue>();
        var candidates = new List<LiveCandidate>(selection.Length);
        var recommendedDates = new List<DateOnly>(selection.Length);
        var availableCash = await LoadCashAsync(query.CompanyId, cancellationToken);
        var now = Now();
        foreach (var obligation in selection)
        {
            if (obligation.SourceId == Guid.Empty || !PaymentBatchObligationTypes.IsSupported(obligation.ObligationType))
            {
                issues.Add(new(PaymentBatchReasonCodes.ObligationIneligible, obligation.SourceId));
                continue;
            }
            var candidate = await LoadCandidateAsync(query.CompanyId, obligation.ObligationType, obligation.SourceId, cancellationToken);
            if (candidate is null)
            {
                issues.Add(new(PaymentBatchReasonCodes.ObligationNotFound, obligation.SourceId));
                continue;
            }

            var duplicate = await HasDuplicateAsync(query.CompanyId, obligation.ObligationType, obligation.SourceId, null, cancellationToken);
            var decision = Evaluate(candidate, query.PlannedExecutionDate, availableCash.GetValueOrDefault(candidate.Currency),
                duplicate, true, now, normalizeInvalidDate: false);
            if (!candidate.BaseEligible || !decision.IsEligible)
                issues.Add(new(candidate.BaseEligible ? decision.ReasonCode : PaymentBatchReasonCodes.ObligationIneligible,
                    candidate.SourceId, candidate.Currency));
            recommendedDates.Add(decision.RecommendedExecutionDate);
            candidates.Add(candidate);
        }

        var totals = candidates.GroupBy(item => item.Currency).OrderBy(group => group.Key, StringComparer.Ordinal).Select(group =>
        {
            var amount = group.Sum(item => item.Amount);
            var cash = availableCash.GetValueOrDefault(group.Key);
            if (!cash.HasValue || cash < amount)
            {
                var reason = cash.HasValue ? PaymentBatchReasonCodes.InsufficientCash : PaymentBatchReasonCodes.CashAvailabilityUnknown;
                issues.Add(new(reason, Currency: group.Key));
            }
            return new PaymentBatchTotalDto(group.Key, amount, cash, cash >= amount);
        }).ToArray();
        var hash = issues.Count == 0 ? Hash(JsonSerializer.Serialize(new
        {
            query.CompanyId, query.PlannedExecutionDate, totals,
            obligations = candidates.Select(item => new
            {
                item.ObligationType, item.SourceId, item.SourceVersion, item.SourceHash, item.Amount, item.Currency,
                item.DueDate, item.Beneficiary.ProfileId, item.Beneficiary.Version,
                item.Beneficiary.EvidenceHash, item.Beneficiary.Destination
            })
        })) : null;
        var obligations = candidates.Select(item => new PaymentBatchAgentReviewObligation(item.ObligationType, item.SourceId,
            item.SourceReference, item.Beneficiary.DisplayName, item.Amount, item.Currency, item.DueDate)).ToArray();
        return new(query.PlannedExecutionDate, recommendedDates.Count == 0 ? query.PlannedExecutionDate : recommendedDates.Min(),
            hash, obligations, totals, issues.Distinct().ToArray());
    }

    public async Task<PaymentBatchDetailDto> PrepareAgentBatchAsync(
        PreparePaymentBatchAgentCommand command, CancellationToken cancellationToken)
    {
        EnsureCommand(command.CompanyId, command.ActorUserId);
        if (command.OriginatingApprovalId == Guid.Empty || string.IsNullOrWhiteSpace(command.ExpectedReviewHash))
            throw Error(PaymentAgentReasonCodes.ReviewChanged, "The preparation requires reviewed payment evidence.");
        var validationKey = FinancePaymentsAgentTools.OperationKey(command.OriginatingApprovalId, "validate");
        return await ExecuteInTransactionAsync(async () =>
        {
            var completed = await _db.PaymentBatchOperations.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.CompanyId == command.CompanyId && item.ActorUserId == command.ActorUserId &&
                    item.OperationType == PaymentBatchOperationTypes.Validate && item.IdempotencyKey == validationKey &&
                    item.ResultStatus == PaymentBatchStatuses.Validated).Select(item => (Guid?)item.BatchId)
                .SingleOrDefaultAsync(cancellationToken);
            if (completed is Guid batchId)
                return (await GetDetailAsync(command.CompanyId, batchId, true, cancellationToken))!;

            var selection = NormalizeAgentSelection(command.Obligations);
            var review = await PreviewAgentSelectionAsync(new(command.CompanyId, command.PlannedExecutionDate, selection), cancellationToken);
            if (!string.Equals(review.ReviewHash, command.ExpectedReviewHash, StringComparison.Ordinal))
                throw Error(review.Issues.FirstOrDefault()?.ReasonCode ?? PaymentAgentReasonCodes.ReviewChanged,
                    "The reviewed payment obligations or beneficiary evidence changed.", true);

            var draft = await CreateAsync(new(command.CompanyId, command.Name, command.PlannedExecutionDate,
                FinancePaymentsAgentTools.OperationKey(command.OriginatingApprovalId, "create"),
                command.ActorUserId, command.CorrelationId), cancellationToken);
            foreach (var obligation in selection)
            {
                draft = await AddObligationAsync(new(command.CompanyId, draft.Summary.Id, obligation.ObligationType,
                    obligation.SourceId, draft.Summary.Version,
                    FinancePaymentsAgentTools.OperationKey(command.OriginatingApprovalId, $"add:{obligation.ObligationType}:{obligation.SourceId:N}"),
                    command.ActorUserId, command.CorrelationId), cancellationToken);
            }
            var validated = await ValidateAsync(new(command.CompanyId, draft.Summary.Id, draft.Summary.Version,
                validationKey, command.ActorUserId, command.CorrelationId), cancellationToken);
            if (validated.Validation?.IsValid != true)
                throw Error(validated.Validation?.Issues.FirstOrDefault()?.ReasonCode ?? PaymentBatchReasonCodes.ValidationRequired,
                    "The payment batch could not be validated from the reviewed evidence.");
            return validated;
        }, cancellationToken);
    }

    public async Task<PaymentBatchAgentSubmissionReview> ReviewAgentSubmissionAsync(GetPaymentBatchQuery query,
        CancellationToken cancellationToken)
    {
        EnsureTenant(query.CompanyId);
        var batch = await LoadBatchAsync(query.CompanyId, query.BatchId, false, cancellationToken);
        var evaluation = await EvaluateBatchAsync(batch, cancellationToken);
        var issues = evaluation.Issues.Select(item => new PaymentBatchAgentReviewIssue(item.ReasonCode,
            evaluation.Obligations.FirstOrDefault(link => link.Id == item.ObligationLinkId)?.SourceId)).ToList();
        var validation = batch.CurrentValidationResultId.HasValue
            ? await _db.PaymentBatchValidationResults.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(item => item.CompanyId == query.CompanyId && item.BatchId == batch.Id &&
                    item.Id == batch.CurrentValidationResultId, cancellationToken)
            : null;
        var ready = validation is { IsValid: true } && batch.Status == PaymentBatchStatuses.Validated && issues.Count == 0;
        if (!ready && issues.Count == 0 && batch.Status is PaymentBatchStatuses.Draft or PaymentBatchStatuses.Validated or
            PaymentBatchStatuses.AwaitingApproval)
            issues.Add(new(batch.Status == PaymentBatchStatuses.AwaitingApproval
                ? PaymentBatchReasonCodes.ApprovalPending : PaymentBatchReasonCodes.ValidationRequired));
        if (ready && !string.Equals(validation!.SourceSetHash, evaluation.SourceSetHash, StringComparison.Ordinal))
        {
            issues.Add(new(PaymentBatchReasonCodes.ApprovalStale));
            ready = false;
        }
        return new(batch.Version, ready ? AgentSubmissionReviewHash(batch, validation!, evaluation) : null, issues);
    }

    private static PaymentBatchAgentSelection[] NormalizeAgentSelection(IReadOnlyList<PaymentBatchAgentSelection> requested)
    {
        if (requested.Count is 0 or > FinancePaymentsAgentTools.MaximumObligations)
            throw Error(PaymentBatchReasonCodes.NoObligations, "Choose between one and twenty exact obligations to review.");
        var selection = requested.Select(item => item with { ObligationType = PaymentBatchObligationTypes.Normalize(item.ObligationType) })
            .OrderBy(item => item.ObligationType, StringComparer.Ordinal).ThenBy(item => item.SourceId).ToArray();
        if (selection.Distinct().Count() != selection.Length)
            throw Error(PaymentBatchReasonCodes.ObligationDuplicate, "Each obligation can appear only once in the selection.");
        return selection;
    }

    private static string AgentSubmissionReviewHash(PaymentBatch batch, PaymentBatchValidationResult validation, BatchEvaluation evaluation) =>
        Hash(JsonSerializer.Serialize(new
        {
            batch.CompanyId, batch.Id, batch.Version, batch.InstructionSetVersion, batch.PlannedExecutionDate,
            batch.CurrentExportArtifactId, validationId = validation.Id, validation.SourceSetHash,
            currentSourceSetHash = evaluation.SourceSetHash, evaluation.Totals,
            issueCodes = evaluation.Issues.Select(issue => issue.ReasonCode).Order(StringComparer.Ordinal)
        }));
}
