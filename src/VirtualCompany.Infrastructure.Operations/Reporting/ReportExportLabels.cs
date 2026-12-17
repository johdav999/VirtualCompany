using System.Globalization;
using System.Resources;
using VirtualCompany.Application.Auth;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

internal static class ReportExportLabels
{
    private static readonly ResourceManager Resources = new(
        "VirtualCompany.Infrastructure.Operations.Reporting.Renderers.ReportExportLabels", typeof(ReportExportLabels).Assembly);

    internal static string Get(string key) => Resources.GetString(key, CultureInfo.CurrentUICulture)
        ?? throw new MissingManifestResourceException($"Missing report label {key}.");

    internal static string Format(string key, params object[] arguments) =>
        string.Format(CultureInfo.CurrentUICulture, Get(key), arguments);

    internal static string CacheSuffix =>
        SupportedUserCultures.TryNormalize(CultureInfo.CurrentUICulture.Name, out var language)
            && language != SupportedUserCultures.Default ? "." + language : "";
}
