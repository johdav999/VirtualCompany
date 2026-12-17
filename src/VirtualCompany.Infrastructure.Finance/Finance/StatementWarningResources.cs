using System.Globalization;
using System.Resources;

namespace VirtualCompany.Infrastructure.Finance;

internal static class StatementWarningResources
{
    private static readonly ResourceManager Resources = new(typeof(StatementWarningResources));

    internal static string Format(string key, params object?[] values) =>
        string.Format(CultureInfo.CurrentUICulture, Resources.GetString(key, CultureInfo.CurrentUICulture)!, values);
}
