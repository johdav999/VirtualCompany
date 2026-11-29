using System.Globalization;
using System.Resources;

namespace VirtualCompany.Web.Localization.Marketing;

public static class MarketingValidationMessages
{
    private static readonly ResourceManager Resources = new(typeof(MarketingResources));

    public static string PurposeLengthError =>
        Resources.GetString(nameof(PurposeLengthError), CultureInfo.CurrentUICulture)!;
}
