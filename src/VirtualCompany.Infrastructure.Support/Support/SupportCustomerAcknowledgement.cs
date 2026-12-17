using System.Security.Cryptography;
using System.Text;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Support;

internal static class SupportCustomerAcknowledgement
{
    internal const string Source = """[{"type":"support_case_receipt"}]""";
    internal static Guid DraftId(Guid company, Guid caseId) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"support-first-receipt:{company:N}:{caseId:N}")).AsSpan(0, 16));

    internal static string Body(string number, string? language) => language?.Split('-')[0].ToLowerInvariant() switch
    {
        "sv" => $"Vi har tagit emot ditt supportärende {number}. Du kan följa ärendet eller skicka mer information via din privata länk.",
        "fr" => $"Nous avons reçu votre demande d’assistance {number}. Votre lien privé vous permet de suivre votre demande ou d’ajouter des précisions.",
        "es" => $"Hemos recibido tu caso de soporte {number}. Puedes seguir el caso o añadir información mediante tu enlace privado.",
        _ => $"We have received your support case {number}. You can track the case or add information using your private link."
    };
    internal static bool Matches(SupportCase c, string body) => new[] { "en", "sv", "fr", "es" }.Any(lang => Body(c.CaseNumber, lang) == body);
}
