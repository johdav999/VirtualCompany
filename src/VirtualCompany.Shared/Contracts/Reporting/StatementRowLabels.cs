using System.Globalization;
using System.Resources;

namespace VirtualCompany.Shared.Reporting;

public static class StatementRowLabels
{
    private static readonly ResourceManager Resources = new(typeof(StatementRowLabels));

    public static string Get(StatementWorkspaceRow row, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentUICulture;
        return culture.TwoLetterISOLanguageName switch
        {
            "sv" => row.LabelSv,
            "en" => row.LabelEn,
            _ => Resources.GetString("Row_" + row.Key, culture) ?? row.LabelEn
        };
    }
}
