using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.Primitives;

namespace VirtualCompany.Web.Localization;

internal sealed class BrowserLanguageProvider : AcceptLanguageHeaderRequestCultureProvider
{
    public override async Task<ProviderCultureResult?> DetermineProviderCultureResult(HttpContext httpContext)
    {
        var requested = await base.DetermineProviderCultureResult(httpContext);
        if (requested is null) return null;

        // Preserve the browser's preference order when mapping regional and neutral tags.
        var candidates = requested.UICultures.Select(tag =>
        {
            var language = tag.ToString().Split('-', 2)[0].ToLowerInvariant();
            return language switch
            {
                "fr" => new StringSegment("fr-FR"),
                "es" => new StringSegment("es-ES"),
                "sv" => new StringSegment("sv-SE"),
                _ => tag
            };
        }).ToList();
        return new ProviderCultureResult(candidates);
    }
}
