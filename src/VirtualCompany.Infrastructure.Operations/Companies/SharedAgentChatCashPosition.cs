using System.Globalization;
using System.Text.Json;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Companies;

// Cash replies saved before chat used the tool registry keep their original localized presentation.
internal static class SharedAgentChatCashPosition
{
    internal const string ResultMessageType = "shared_chat_finance_cash";
    private const string SnapshotKey = "cash_snapshot";

    internal static string Render(Message message, CultureInfo culture)
    {
        var swedish = culture.TwoLetterISOLanguageName == "sv";
        var snapshot = message.StructuredPayload.GetValueOrDefault(SnapshotKey)?.Deserialize<CashSnapshot>();
        if (snapshot?.Amount is not { } amount)
            return swedish
                ? "Ekonomi har inget verifierat saldo i en gemensam valuta. Du hittar underlaget under Likviditetsposition."
                : "Finance has no verified cash balance in a single currency. See Cash position for the underlying records.";

        var money = $"{snapshot.Currency} {amount.ToString("N2", culture)}";
        var asOf = snapshot.AsOfUtc.ToString("yyyy-MM-dd HH:mm", culture);
        return swedish
            ? $"Tillgängliga likvida medel är {money} enligt likviditetspositionen per {asOf} UTC."
            : $"Available cash is {money} according to the Finance cash position as of {asOf} UTC.";
    }

    private sealed record CashSnapshot(decimal? Amount, string Currency, DateTime AsOfUtc);
}
