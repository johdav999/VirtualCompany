using System.Resources;

namespace VirtualCompany.Web.Localization.Marketing;

public sealed class MarketingResources
{
    private static readonly ResourceManager Resources = new(typeof(MarketingResources));

    internal static string Get(string key) => Resources.GetString(key) ?? throw new MissingManifestResourceException(key);
}
