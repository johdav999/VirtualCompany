using VirtualCompany.Application.Finance;

namespace VirtualCompany.Infrastructure.Finance;

internal sealed class SpirisFinanceIntegrationApplicationDefinition : IFinanceIntegrationApplicationDefinition
{
    internal static readonly string[] ReadScopes =
        ["ea:api", "offline_access", "ea:sales_readonly", "ea:purchase_readonly"];

    public FinanceIntegrationApplicationDefinition Definition { get; } = new(
        FinanceIntegrationProviderKeys.Spiris, "Spiris", "FinanceIntegrations:Spiris",
        "/finance/integrations/spiris/callback", ReadScopes, ReadScopes, ReadScopes, RequireSecureCallback: true);
}
