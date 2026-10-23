using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Finance;

internal sealed partial class SimulatedBankProvider
{
    public async Task<BankFeedProviderPage> GetTransactionsAsync(Guid companyId, string providerConsentId,
        BankProviderCredentialBundle credentials, BankFeedProviderPageRequest request, CancellationToken ct)
    {
        var binding = await FeedBindingAsync(companyId, providerConsentId, credentials, request.ProviderAccountAccessReference, ct);
        if (request.TransactionStatus is not ("booked" or "pending") || request.DateTo < request.DateFrom || request.DateTo.DayNumber - request.DateFrom.DayNumber > 730 || request.ContinuationToken is not null)
            throw SimulatedBankBindingGuard.Denied("The simulated feed requires a finite date window and no cursor.");
        var from = request.DateFrom.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var to = request.DateTo.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc);
        var rows = request.TransactionStatus == "pending" ? new List<SimulatedBankTransaction>() :
            await db.Set<SimulatedBankTransaction>().IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId && x.BindingId == binding.Id && x.BookedUtc >= from && x.BookedUtc <= to)
                .OrderBy(x => x.BookedUtc).ThenBy(x => x.Id).ToListAsync(ct);
        return new(rows.Select(x => new BankFeedProviderTransaction($"simulated:{x.Id:N}", "booked", x.BookedUtc, x.BookedUtc, x.BookedUtc,
            x.Amount, x.Currency, x.Reference, x.Counterparty, x.ExecutionId.HasValue ? Reference(x.ExecutionId.Value) : $"simulated:{x.Id:N}")).ToArray(), null,
            JsonSerializer.SerializeToUtf8Bytes(new { mode = "simulated", bindingId = binding.Id, transactions = rows.Select(SimulatedBankService.Map) }), "application/json", $"simulated-feed:{binding.Id:N}");
    }
    public async Task<BankFeedProviderBalances> GetBalancesAsync(Guid companyId, string providerConsentId,
        BankProviderCredentialBundle credentials, string providerAccountAccessReference, CancellationToken ct)
    {
        await FeedBindingAsync(companyId, providerConsentId, credentials, providerAccountAccessReference, ct);
        // No fictional cash balance: seeded receipts are transactions, not authority to assert available funds.
        return new([], JsonSerializer.SerializeToUtf8Bytes(new { mode = "simulated", balances = Array.Empty<object>() }), "application/json", "simulated-no-balance");
    }
    private async Task<SimulatedBankBinding> FeedBindingAsync(Guid companyId, string consent, BankProviderCredentialBundle credentials, string access, CancellationToken ct)
    {
        if (!consent.StartsWith("simulated:", StringComparison.Ordinal) || !Guid.TryParseExact(consent[10..], "N", out var id) || access != consent)
            throw SimulatedBankBindingGuard.Denied("The simulated consent and account reference must match.");
        var b = await guard.RequireAsync(companyId, id, ct);
        if (credentials.AccessToken != b.Fingerprint || credentials.ProviderCredential != "simulated") throw SimulatedBankBindingGuard.Denied("The simulated credential does not match the persisted binding.");
        return b;
    }
}
