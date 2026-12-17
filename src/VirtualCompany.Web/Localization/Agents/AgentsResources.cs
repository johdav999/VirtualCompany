using System.Resources;

namespace VirtualCompany.Web.Localization.Agents;

public sealed class AgentsResources;

internal static class AgentResourceText
{
    private static readonly ResourceManager Resources = new(typeof(AgentsResources));

    internal static string Get(string key) => Resources.GetString(key) ?? throw new MissingManifestResourceException(key);
}
