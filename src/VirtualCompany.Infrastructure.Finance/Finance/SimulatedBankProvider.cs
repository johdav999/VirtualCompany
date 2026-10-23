using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Finance;

// Deliberately has no HTTP client or external provider dependency. Every result is database backed.
internal sealed partial class SimulatedBankProvider(VirtualCompanyDbContext db, SimulatedBankBindingGuard guard,
    ITestCompanyExecutionBoundary boundary, IServiceProvider services, TimeProvider clock)
    : IPaymentInitiationProvider, IBankFeedProvider
{
    public string ProviderKey => SimulatedBankBindingGuard.ProviderKey;
    public PaymentInitiationProviderDescriptor Descriptor => new(ProviderKey, "Simulated bank — no live funds", true,
        [PaymentRails.SepaCreditTransfer, PaymentRails.Bankgiro, PaymentRails.Plusgiro]);

    public async Task<PaymentProviderSubmissionResult> SubmitAsync(PaymentProviderSubmissionRequest r, CancellationToken ct)
    {
        var native = await NativeAsync(r.CompanyId, r.ExecutionId, ct);
        var binding = await guard.RequireAsync(r.CompanyId, native.BankConnectionId, ct);
        var outcome = await boundary.ExecuteAsync(new(r.CompanyId, binding.Generation, native.RequestedByUserId, $"simulated-payment:{r.ExecutionId:N}"), "workflow", token =>
            SimulatedBankService.MutateAsync(db, r.CompanyId, async () => {
                binding = await guard.RequireAsync(r.CompanyId, native.BankConnectionId, token);
                var snapshot = await services.GetRequiredService<PaymentExecutionAuthorityValidator>().ValidateAsync(r.CompanyId, native.BatchId, null, native.BankConnectionId, native.CompanyBankAccountId, token);
                var expected = snapshot.Instructions.Select(x => new PaymentProviderInstruction(x.Id, x.ObligationLinkId, x.Sequence, x.ExecutionDate, x.Amount, x.Currency, x.PaymentReference, x.BeneficiaryName, x.Rail, x.Destination, x.ContentHash)).ToArray();
                if (native.ProviderKey != ProviderKey || native.ApprovalBindingId != snapshot.Approval.Id || native.InstructionSetVersion != snapshot.Batch.InstructionSetVersion ||
                    r.BusinessIdempotencyKey != native.BusinessIdempotencyKey || r.ProviderConsentId != SimulatedBankBindingGuard.Consent(binding.Id) ||
                    r.InstitutionId != snapshot.Connection.InstitutionId || r.Credentials.AccessToken != binding.Fingerprint || r.Instructions.Count is < 1 or > 100 ||
                    !expected.SequenceEqual(r.Instructions) || expected.Any(x => x.Amount <= 0 || x.Amount > 1000000 || x.Currency != binding.Currency) || expected.Sum(x => x.Amount) > 1000000)
                    throw SimulatedBankBindingGuard.Denied("The simulated submission differs from the exact approved execution, account or credentials.");
                var hash = SimulatedBankBindingGuard.Hash(JsonSerializer.Serialize(new { r.BusinessIdempotencyKey, r.ExecutionId, r.Instructions }));
                var row = await db.Set<SimulatedBankPayment>().IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == r.CompanyId && x.Id == r.ExecutionId, token);
                if (row is not null && row.RequestHash != hash) throw SimulatedBankBindingGuard.Denied("Conflicting simulated payment replay.");
                if (row is not null && row.Status != "temporary_failure") return (row.Status, false);
                if (row is null) {
                    var status = binding.PaymentOutcome switch { "rejected" => "RJCT", "temporary_failure" => "temporary_failure", _ => "ACSC" };
                    row = new(r.ExecutionId, r.CompanyId, binding.Id, hash, status, clock.GetUtcNow().UtcDateTime); db.Add(row);
                } else row.Complete();
                if (row.Status == "ACSC") {
                    var key = $"payment:{r.ExecutionId:N}";
                    if (!await db.Set<SimulatedBankTransaction>().IgnoreQueryFilters().AnyAsync(x => x.CompanyId == r.CompanyId && x.BindingId == binding.Id && x.BusinessKey == key, token)) {
                        if (await db.Set<SimulatedBankTransaction>().IgnoreQueryFilters().CountAsync(x => x.CompanyId == r.CompanyId && x.BindingId == binding.Id, token) >= 10000)
                            throw SimulatedBankBindingGuard.Denied("The simulated binding reached its 10,000 transaction limit.");
                        var booked = expected.Max(x => x.ExecutionDate).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                        if (Math.Abs((booked - clock.GetUtcNow().UtcDateTime).TotalDays) > 365) throw SimulatedBankBindingGuard.Denied("Simulated payment dates must be within one year.");
                        db.Add(new SimulatedBankTransaction(SimulatedBankBindingGuard.Identity($"{binding.Id:N}:{key}"), r.CompanyId, binding.Id, key,
                            -expected.Sum(x => x.Amount), binding.Currency, booked, $"Simulated payment {r.ExecutionId:N}", "Simulated supplier payment batch", hash, r.ExecutionId));
                    }
                }
                await db.SaveChangesAsync(token); return (row.Status, binding.PaymentOutcome == "ambiguous");
            }, token), ct);
        if (outcome.Item1 == "temporary_failure") throw new PaymentProviderOperationException(PaymentExecutionReasonCodes.ProviderUnavailable, "Simulated temporary failure before acceptance; safe bounded retry.", true, false);
        if (outcome.Item2) throw new PaymentProviderOperationException(PaymentExecutionReasonCodes.SubmissionAmbiguous, "Simulated lost response; reconcile the retained simulated reference without resubmission.", false, true, providerPaymentId: Reference(r.ExecutionId));
        return new(Reference(r.ExecutionId), null, outcome.Item1, true, false, false, Reference(r.ExecutionId),
            outcome.Item1 == "RJCT" ? "simulated_rejection" : null, "Simulated result; no live funds moved.",
            r.Instructions.Select(x => new PaymentProviderInstructionStatus(x.InstructionId, Reference(r.ExecutionId), outcome.Item1, null, "Simulated", true)).ToArray());
    }
    public async Task<PaymentProviderStatusResult> GetStatusAsync(Guid companyId, string providerPaymentId, CancellationToken ct)
    {
        var id = Parse(providerPaymentId); var native = await NativeAsync(companyId, id, ct);
        await guard.CheckAsync(companyId, native.BankConnectionId, native.CompanyBankAccountId, ct);
        var row = await db.Set<SimulatedBankPayment>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct)
            ?? throw SimulatedBankBindingGuard.Denied("No persisted simulated payment matches this company/reference.");
        if (row.Status == "temporary_failure") throw new PaymentProviderOperationException(PaymentExecutionReasonCodes.ProviderUnavailable, "Simulated payment was never accepted.", false, false);
        var approval = await db.PaymentBatchApprovalBindings.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == native.ApprovalBindingId, ct);
        if (approval?.Status != PaymentBatchApprovalBindingStatuses.Approved || approval.InstructionSetVersion != native.InstructionSetVersion ||
            !await db.PaymentBatches.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.Id == native.BatchId && x.Status == PaymentBatchStatuses.Approved && x.InstructionSetVersion == native.InstructionSetVersion, ct))
            throw SimulatedBankBindingGuard.Denied("The simulated payment approval is no longer current.");
        var instructions = await db.PaymentExecutionInstructions.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && x.ExecutionId == id).OrderBy(x => x.Sequence).ToListAsync(ct);
        return new(providerPaymentId, row.Status, true, false, false, null, "Simulated status; no live funds moved.", null, providerPaymentId,
            instructions.Select(x => new PaymentProviderInstructionStatus(x.PaymentInstructionId, providerPaymentId, row.Status, null, "Simulated", true)).ToArray());
    }
    public async Task<PaymentProviderCancelResult> CancelAsync(Guid companyId, string providerPaymentId, CancellationToken ct)
    {
        await GetStatusAsync(companyId, providerPaymentId, ct);
        throw new PaymentProviderOperationException(PaymentExecutionReasonCodes.CancellationUnsafe, "Simulated accepted payments are final. Cancel queued work before submission.", false, false);
    }
    public Task<PaymentProviderWebhookEvent> ValidateWebhookAsync(string authorizationHeader, ReadOnlyMemory<byte> payload, CancellationToken ct) =>
        throw new PaymentProviderOperationException(PaymentExecutionReasonCodes.WebhookInvalid, "The simulated adapter accepts no external webhooks.", false, false);
    private async Task<PaymentBatchExecution> NativeAsync(Guid companyId, Guid id, CancellationToken ct) =>
        await db.PaymentBatchExecutions.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct)
        ?? throw SimulatedBankBindingGuard.Denied("A native approved execution is required.");
    private static string Reference(Guid id) => $"simulated-payment:{id:N}";
    private static Guid Parse(string value) => value.StartsWith("simulated-payment:", StringComparison.Ordinal) && Guid.TryParseExact(value[18..], "N", out var id) ? id : throw SimulatedBankBindingGuard.Denied("Use a retained simulated payment reference.");
}
