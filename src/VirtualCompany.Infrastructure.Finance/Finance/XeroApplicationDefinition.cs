using System.Globalization;
using VirtualCompany.Application.Finance;

namespace VirtualCompany.Infrastructure.Finance;

internal sealed class XeroApplicationDefinition : IFinanceIntegrationApplicationDefinition
{
    internal static readonly string[] Scopes =
        ["offline_access", "accounting.invoices", "accounting.settings.read", "accounting.reports.banksummary.read"];

    public FinanceIntegrationApplicationDefinition Definition { get; } = new(
        FinanceIntegrationProviderKeys.Xero, "Xero", "Xero", "/finance/integrations/xero/callback",
        Scopes, Scopes, Scopes, RequireSecureCallback: true);
}

public sealed class XeroConnectionException(string english, string swedish, bool reconnect = false)
    : InvalidOperationException(MessageFor(english, swedish))
{
    public bool RequiresReconnect { get; } = reconnect;

    internal static string MessageFor(string english, string swedish) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv" ? swedish : english;
}
