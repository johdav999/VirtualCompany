using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Finance;

namespace VirtualCompany.Infrastructure.Finance;

internal sealed class XeroFinanceIntegrationProvider(XeroOAuthService oauth, XeroSyncService sync)
    : IFinanceIntegrationProvider
{
    public string ProviderKey => FinanceIntegrationProviderKeys.Xero;
    public string DisplayName => "Xero";
    public IReadOnlyCollection<string> Capabilities { get; } = ["invoices", "receivables", "bank_balances", "invoice_draft_export"];
    public IFinanceIntegrationOAuthService OAuth => oauth;
    public IFinanceIntegrationSyncService Sync => sync;
    public IFinanceIntegrationMapper Mapper => sync;
    public IFinanceIntegrationWriteCommandService? WriteCommands => null;
    public bool CanOwnAccountingPeriods => true;
}

internal static class XeroFinanceIntegrationRegistration
{
    public static void AddXeroFinanceIntegration(this IServiceCollection services)
    {
        services.AddSingleton<IFinanceIntegrationApplicationDefinition, XeroApplicationDefinition>();
        services.AddHttpClient<XeroOAuthClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHttpClient<XeroAccountingReadClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddScoped<XeroOAuthService>();
        services.AddKeyedScoped<IFinanceIntegrationOAuthService>(FinanceIntegrationProviderKeys.Xero,
            (provider, _) => provider.GetRequiredService<XeroOAuthService>());
        services.AddScoped<XeroSyncService>();
        services.AddXeroInvoiceExports();
        services.AddScoped<IFinanceIntegrationProvider, XeroFinanceIntegrationProvider>();
    }
}
