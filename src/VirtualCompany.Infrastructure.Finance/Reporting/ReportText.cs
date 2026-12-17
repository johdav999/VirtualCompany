using System.Collections;
using System.Globalization;
using System.Resources;
using VirtualCompany.Application.Auth;

namespace VirtualCompany.Infrastructure.Finance.Reporting;

internal static class ReportText
{
    private static readonly ResourceManager Resources = new(typeof(ReportText));

    private static readonly Lazy<Dictionary<string, string>> CaptionKeys = new(() =>
    {
        var index = new Dictionary<string, string>(StringComparer.Ordinal);
        // A retained caption may have been produced in any supported language.
        var cultures = SupportedUserCultures.All.Select(name => CultureInfo.GetCultureInfo(name))
            .Prepend(CultureInfo.InvariantCulture);
        foreach (var culture in cultures)
        {
            if (Resources.GetResourceSet(culture, true, false) is not { } entries) continue;
            foreach (DictionaryEntry entry in entries)
                index.TryAdd((string)entry.Value!, (string)entry.Key);
        }
        return index;
    });

    internal static string Caption(string caption) =>
        CaptionKeys.Value.TryGetValue(caption, out var key) ? Get(key) : caption;

    internal static string Get(string key) =>
        Resources.GetString(key) ?? throw new MissingManifestResourceException(key);
}
