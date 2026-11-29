using System.Globalization;
using System.Resources;
using Microsoft.Maui.Controls.Xaml;

namespace VirtualCompany.Mobile.Localization;

[ContentProperty(nameof(Key))]
[AcceptEmptyServiceProvider]
public sealed class MobileTextExtension : IMarkupExtension<string>
{
    private static readonly ResourceManager Resources = new(
        "VirtualCompany.Mobile.Localization.MobileResources", typeof(MobileTextExtension).Assembly);

    public string Key { get; set; } = string.Empty;

    public string ProvideValue(IServiceProvider serviceProvider) => Get(Key);

    object IMarkupExtension.ProvideValue(IServiceProvider serviceProvider) => ProvideValue(serviceProvider);

    internal static string Get(string key)
    {
        var culture = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv"
            ? CultureInfo.GetCultureInfo("sv-SE")
            : CultureInfo.InvariantCulture;
        return Resources.GetString(key, culture) ?? key;
    }

    internal static string Format(string key, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), arguments);
}
