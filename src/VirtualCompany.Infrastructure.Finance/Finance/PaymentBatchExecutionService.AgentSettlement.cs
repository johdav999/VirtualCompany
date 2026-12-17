using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Finance;

internal sealed partial class PaymentBatchExecutionService
{
    public async Task<IReadOnlyList<PaymentBatchAgentExecutionSummary>> ListAgentExecutionSummariesAsync(
        Guid companyId, IReadOnlyCollection<Guid> batchIds, CancellationToken cancellationToken)
    {
        EnsureTenant(companyId);
        var ids = batchIds.Distinct().Take(FinancePaymentsAgentTools.MaximumObligations).ToArray();
        if (ids.Length == 0)
            return [];
        var rows = db.PaymentBatchExecutions.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && ids.Contains(item.BatchId));
        return await rows.Where(item => item.Id == rows.Where(other => other.BatchId == item.BatchId)
                .OrderByDescending(other => other.CreatedUtc).ThenByDescending(other => other.Id)
                .Select(other => other.Id).FirstOrDefault())
            .Select(item => new PaymentBatchAgentExecutionSummary(item.BatchId, item.Id, item.Status, item.ReasonCode,
                item.ProviderAcceptedUtc, item.ProviderCompletedUtc, item.SettledUtc)).ToListAsync(cancellationToken);
    }

    public async Task<PaymentBatchAgentSettlementReview> ReviewAgentSettlementAsync(
        Guid companyId, Guid batchId, Guid executionId, Guid bankTransactionId, CancellationToken cancellationToken)
    {
        EnsureTenant(companyId);
        var execution = await db.PaymentBatchExecutions.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == companyId && item.Id == executionId && item.BatchId == batchId,
                cancellationToken) ?? throw Error(PaymentExecutionReasonCodes.NotFound, "The execution does not belong to this company and batch.");
        var bank = await db.BankTransactions.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == companyId && item.Id == bankTransactionId, cancellationToken);
        PaymentBatchAgentSettlementReview Result(string? reason, string? hash = null) =>
            new(batchId, executionId, execution.Version, bankTransactionId, bank?.SourceVersion, bank?.AbsoluteAmount,
                bank?.Currency, bank?.BookingDate, hash, reason);
        if (execution.Status == PaymentExecutionStatuses.ReconciliationRequired)
            return Result(PaymentExecutionReasonCodes.StatusReconciliationRequired);
        if (execution.Status != PaymentExecutionStatuses.ProviderCompleted || !execution.ProviderCompletedUtc.HasValue || bank is null)
            return Result(PaymentExecutionReasonCodes.SettlementEvidenceMissing);

        var instructions = await db.PaymentExecutionInstructions.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.ExecutionId == executionId)
            .OrderBy(item => item.Sequence)
            .Select(item => new { item.Id, item.Amount, item.Currency, item.Status, item.PaymentId,
                item.PaymentAllocationId, item.ProviderTransactionId })
            .ToListAsync(cancellationToken);
        if (instructions.Count == 0 || instructions.Any(item => !item.PaymentId.HasValue || !item.PaymentAllocationId.HasValue))
            return Result(PaymentExecutionReasonCodes.SettlementEvidenceMissing);
        if (bank.Amount >= 0m || bank.AbsoluteAmount != instructions.Sum(item => item.Amount) ||
            bank.BankAccountId != execution.CompanyBankAccountId ||
            instructions.Any(item => !string.Equals(item.Currency, bank.Currency, StringComparison.OrdinalIgnoreCase)))
            return Result(PaymentExecutionReasonCodes.SettlementMismatch);
        if (bank.ReconciledAmount != 0m ||
            await db.PaymentBatchSettlements.IgnoreQueryFilters().AsNoTracking().AnyAsync(item => item.CompanyId == companyId &&
                item.BankTransactionId == bank.Id, cancellationToken))
            return Result(PaymentAgentReasonCodes.BankRowAlreadyMatched);

        var feedRows = await db.BankFeedSourceTransactions.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.BankTransactionId == bank.Id &&
                item.Status == BankFeedSourceTransactionStatuses.Booked && item.BookingDateUtc != null)
            .Select(item => new { item.Id, item.Version, item.ProviderTransactionReference, item.ContentHash })
            .ToListAsync(cancellationToken);
        var statementRows = await db.BankStatementImportRows.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.BankTransactionId == bank.Id &&
                item.RowIdentity == bank.RowIdentity && item.RowContentHash == bank.RowContentHash)
            .Select(item => new { item.Id, item.BankStatementImportId, item.RowContentHash })
            .OrderBy(item => item.Id).ToListAsync(cancellationToken);
        if (feedRows.Count == 0 && statementRows.Count == 0)
            return Result(PaymentAgentReasonCodes.BankRowNotBooked);

        var references = new[] { execution.ProviderPaymentId, instructions.Count == 1 ? instructions[0].ProviderTransactionId : null }
            .Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!).ToHashSet(StringComparer.Ordinal);
        // Test-company settlements have an exact reference enforced again by the owning simulation boundary.
        if (execution.ProviderKey == SimulatedBankBindingGuard.ProviderKey)
            references.Add($"simulated-payment:{execution.Id:N}");
        var exactReference = feedRows.Select(item => item.ProviderTransactionReference)
            .Append(bank.ExternalReference).FirstOrDefault(reference => reference is not null && references.Contains(reference));
        if (exactReference is null)
            return Result(PaymentAgentReasonCodes.ExactBankReferenceRequired);
        if (await db.BankFeedSourceTransactions.IgnoreQueryFilters().AsNoTracking().AnyAsync(item => item.CompanyId == companyId &&
                item.Status == BankFeedSourceTransactionStatuses.Booked && item.BankTransactionId.HasValue &&
                item.BankTransactionId != bank.Id && item.ProviderTransactionReference == exactReference, cancellationToken) ||
            await db.BankTransactions.IgnoreQueryFilters().AsNoTracking().AnyAsync(item => item.CompanyId == companyId &&
                item.Id != bank.Id && item.BankAccountId == bank.BankAccountId && item.ExternalReference == exactReference, cancellationToken))
            return Result(PaymentAgentReasonCodes.ExactBankReferenceRequired);

        var allocationIds = instructions.Select(item => item.PaymentAllocationId!.Value).ToArray();
        var allocations = await db.PaymentAllocations.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == companyId && allocationIds.Contains(item.Id) && item.ReversedUtc == null)
            .Select(item => new { item.Id, item.PaymentId, item.AllocatedAmount, item.Currency, item.UpdatedUtc })
            .OrderBy(item => item.Id).ToListAsync(cancellationToken);
        if (allocations.Count != instructions.Count || instructions.Any(instruction => !allocations.Any(allocation =>
                allocation.Id == instruction.PaymentAllocationId && allocation.PaymentId == instruction.PaymentId &&
                allocation.AllocatedAmount == instruction.Amount && allocation.Currency == instruction.Currency)))
            return Result(PaymentExecutionReasonCodes.SettlementEvidenceMissing);
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            companyId, batchId, executionId, execution.Version, execution.ProviderCompletedUtc, execution.RequestHash,
            bankTransactionId, bank.SourceVersion, bank.BankAccountId, bank.RowContentHash, bank.BookingDate,
            bank.Amount, bank.Currency, exactReference, instructions, allocations,
            feed = feedRows.OrderBy(item => item.Id), statementRows
        }))).ToLowerInvariant();
        return Result(null, hash);
    }

    private async Task<PaymentBatchExecutionDto> ExecuteReviewedSettlementAsync(
        SettlePaymentBatchExecutionCommand command, CancellationToken cancellationToken)
    {
        if (command.ExpectedAgentReviewHash is null || !db.Database.IsRelational() || db.Database.CurrentTransaction is not null)
            return await SettleCoreAsync(command, cancellationToken);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var result = await SettleCoreAsync(command, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        });
    }
}
