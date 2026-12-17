using System.Resources;

namespace VirtualCompany.Infrastructure.Operations.Companies;

internal static class MobileSummaryText
{
    private static readonly ResourceManager Resources = new(typeof(MobileSummaryText));

    internal static string Get(string key) =>
        Resources.GetString(key) ?? throw new MissingManifestResourceException(key);
}
