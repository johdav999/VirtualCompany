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

    internal static CultureInfo InterfaceCulture => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
    {
        "es" => CultureInfo.GetCultureInfo("es-ES"),
        "fr" => CultureInfo.GetCultureInfo("fr-FR"),
        "sv" => CultureInfo.GetCultureInfo("sv-SE"),
        _ => CultureInfo.GetCultureInfo("en-GB")
    };

    internal static string Get(string key, string? fallback = null) =>
        Resources.GetString(key, InterfaceCulture) ?? fallback ?? key;

    internal static string Format(string key, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), arguments);
}
