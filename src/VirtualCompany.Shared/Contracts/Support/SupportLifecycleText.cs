using System.Globalization;
using System.Resources;

namespace VirtualCompany.Shared.Contracts.Support;

public static class SupportLifecycleText
{
    private static readonly ResourceManager Resources = new(typeof(SupportLifecycleText));
    public static string Get(string key, string? language = null)
    {
        var culture = CultureInfo.CurrentUICulture;
        if (!string.IsNullOrWhiteSpace(language))
        {
            try { culture = CultureInfo.GetCultureInfo(language); }
            catch (CultureNotFoundException) { culture = CultureInfo.InvariantCulture; }
        }
        return Resources.GetString(key, culture) ?? throw new InvalidOperationException($"Missing support resource '{key}'.");
    }
}
