using System.Resources;

namespace VirtualCompany.Web.Localization.Marketing;

public sealed class MarketingOutcomeResources
{
    private static readonly ResourceManager Resources = new(typeof(MarketingOutcomeResources));
    public static string Describe(string message) => Resources.GetString(message) ?? message;
}
