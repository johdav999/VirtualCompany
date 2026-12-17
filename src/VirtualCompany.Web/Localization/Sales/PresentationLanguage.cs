using Microsoft.Extensions.Localization;

namespace VirtualCompany.Web.Localization.Sales;

public static class PresentationLanguage
{
    public static string Code(string language) =>
        language.Split('-', 2)[0].ToLowerInvariant();

    public static string EditorValue(string language) =>
        language.ToLowerInvariant() switch
        {
            "sv" or "sv-se" => "sv-SE",
            "es" or "es-es" => "es-ES",
            "fr" or "fr-fr" => "fr-FR",
            "en" or "en-gb" => "en",
            _ => language
        };

    public static string Label(string language, IStringLocalizer<SalesResources> text) =>
        Code(language) switch
        {
            "en" => text["EditorEnglish"],
            "sv" => text["EditorSwedish"],
            "es" => text["EditorSpanish"],
            "fr" => text["EditorFrench"],
            _ => language
        };
}
