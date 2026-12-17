using System.Globalization;
using System.Resources;

namespace VirtualCompany.Infrastructure.Finance;

internal static class BillingDocumentText
{
    private static readonly ResourceManager Resources = new(typeof(BillingDocumentText));

    internal static string Get(string locale, string key) =>
        Resources.GetString(key, CultureInfo.GetCultureInfo(locale))
        ?? throw new MissingManifestResourceException($"Missing billing document text for {key}.");

    internal static string ReminderBody(string locale, string invoiceNumber, DateOnly dueDate, decimal amount, string currency)
    {
        var culture = CultureInfo.GetCultureInfo(locale);
        var localizedDateAndAmount = locale is "es-ES" or "fr-FR";
        return Format(locale, "ReminderBody", invoiceNumber,
            dueDate.ToString(localizedDateAndAmount ? "d" : "yyyy-MM-dd", culture),
            amount.ToString(localizedDateAndAmount ? "N2" : "0.00", culture), currency);
    }

    internal static string Format(string locale, string key, params object[] arguments) =>
        string.Format(CultureInfo.GetCultureInfo(locale), Get(locale, key), arguments);
}
