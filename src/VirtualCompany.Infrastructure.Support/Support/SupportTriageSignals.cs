using System.Text;
using System.Text.RegularExpressions;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Support;

internal sealed record SupportTriageSignals(string Category, bool HighPriority, bool Negative, string? Language)
{
    private static readonly (string Language, string[] Markers)[] LanguageMarkers =
    [
        ("sv-SE", ["hej", "jag", "har", "min", "mitt", "inte", "faktura", "fakturan", "betalat", "brådskande", "återbetalning", "lösenord", "tack"]),
        ("fr-FR", ["bonjour", "merci", "mon", "ma", "une", "facture", "paiement", "remboursement", "pouvez", "impossible", "problème"]),
        ("es-ES", ["hola", "gracias", "mi", "una", "factura", "pago", "reembolso", "pueden", "contraseña", "urgente", "problema"]),
        ("en", ["hello", "please", "thanks", "the", "my", "invoice", "payment", "refund", "password", "cannot", "issue"])
    ];

    internal static SupportTriageSignals Classify(string subject, string body)
    {
        // Restrict evidence to the current customer message. Quoted mail, previous
        // agent replies and internal notes can describe unrelated or resolved issues.
        var text = (subject + " " + string.Join(" ", body.Split('\n').TakeWhile(line =>
            !line.TrimStart().StartsWith('>') && !line.Contains("-----Original Message-----", StringComparison.OrdinalIgnoreCase))))
            .Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var words = Regex.Matches(text, @"[\p{L}\p{N}]+").Select(match => match.Value).ToHashSet(StringComparer.Ordinal);
        bool Has(params string[] stems) => stems.Any(stem => words.Any(word => word.StartsWith(stem, StringComparison.Ordinal)));
        var category = Has("refund", "credit", "återbetal", "kredit", "reembols", "rembours", "avoir") ? SupportCaseCategories.Refund :
            Has("invoice", "payment", "billing", "faktur", "betala", "betalning", "debiter", "factur", "pago", "cobr", "paiement", "prélèv") ? SupportCaseCategories.Billing :
            Has("password", "login", "lösenord", "inlogg", "contraseña", "connexion", "identifiant") || text.Contains("mot de passe") || text.Contains("logga in") || text.Contains("iniciar sesión") ? SupportCaseCategories.AccountAccess :
            Has("crash", "bug", "error", "krasch", "felmeddel", "fallo", "erreur", "panne") ? SupportCaseCategories.BugReport :
            Has("cancel", "churn", "avsluta", "uppsäg", "cancelar", "résili", "annuler") || text.Contains("säga upp") ? SupportCaseCategories.ChurnRisk :
            Has("complaint", "angry", "unacceptable", "klagomål", "missnöjd", "oacceptabel", "queja", "inaceptable", "réclamation", "inacceptable") ? SupportCaseCategories.Complaint :
            SupportCaseCategories.GeneralQuestion;
        var urgent = Has("urgent", "asap", "immediately", "brådsk", "akut", "omedelbar", "inmediat", "immédiat");
        var negative = category is SupportCaseCategories.ChurnRisk or SupportCaseCategories.Complaint || Has("unhappy", "missnöjd", "insatisf");
        var candidates = LanguageMarkers.Select(row => (row.Language, Score: row.Markers.Count(words.Contains)))
            .OrderByDescending(row => row.Score).Take(2).ToArray();
        var language = candidates[0].Score >= 2 && candidates[0].Score > candidates[1].Score ? candidates[0].Language : null;
        return new(category, urgent || category is SupportCaseCategories.ChurnRisk or SupportCaseCategories.Complaint, negative, language);
    }
}
