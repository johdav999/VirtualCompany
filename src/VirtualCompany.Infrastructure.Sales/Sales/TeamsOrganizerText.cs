using System.Resources;

namespace VirtualCompany.Infrastructure.Sales.Sales;

internal static class TeamsOrganizerText
{
    private static readonly ResourceManager Resources = new(typeof(TeamsOrganizerText));

    internal static string Get(string key) =>
        Resources.GetString(key) ?? throw new MissingManifestResourceException(key);
}
