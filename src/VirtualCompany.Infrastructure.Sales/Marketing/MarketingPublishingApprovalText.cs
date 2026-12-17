using System.Resources;

namespace VirtualCompany.Infrastructure.Sales;

internal sealed class MarketingPublishingApprovalText
{
    private static readonly ResourceManager Text = new(typeof(MarketingPublishingApprovalText));
    internal static string Get(string key) => Text.GetString(key) ?? throw new MissingManifestResourceException(key);
}
