using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportDiscordTicketHandoff(VirtualCompanyDbContext db, IDiscordSupportApi api,
    IAuditEventWriter audit, TimeProvider clock)
{
    // Called after privacy validation while the processor holds the company lock.
    internal async Task ProcessAsync(SupportDiscordConnection connection, SupportDiscordTicket ticket, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (!ticket.CanProcessHandoff(now)) return;

        var sourceChannel = ticket.SourceChannelId!;
        var ticketLink = "https://discord.com/channels/" + DiscordSupportIds.Require(connection.GuildId)
            + "/" + DiscordSupportIds.Require(ticket.ChannelId);
        var language = await db.Companies.Where(x => x.Id == ticket.CompanyId).Select(x => x.Language).SingleAsync(ct);
        var locale = language?.Split('-', 2)[0].ToLowerInvariant();

        if (ticket.HandoffState == "attempting")
        {
            // A lost response or worker restart may leave a visible Discord post.
            // Reconcile against both the original message and its private link.
            var attemptedAt = ticket.HandoffAttemptedUtc ?? now;
            try
            {
                var existing = await api.FindTicketLinkAsync(sourceChannel, ticket.InteractionId, ticketLink, attemptedAt, ct);
                if (existing is not null) ticket.ConfirmHandoff(existing.Id);
                else ticket.FailHandoff("discord_handoff_unconfirmed", uncertain: true);
            }
            catch (SupportDiscordException ex)
            {
                var retry = ex.Retryable && now < attemptedAt.AddMinutes(5) ? now.AddMinutes(1) : (DateTime?)null;
                ticket.FailHandoff(ex.Code, uncertain: true, retry);
            }
        }
        else
        {
            ticket.AttemptHandoff(now);
            await db.SaveChangesAsync(ct);
            var key = $"discord-ticket-handoff:{ticket.CompanyId:N}:{ticket.Id:N}";
            var nonce = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24];
            var body = locale switch
            {
                "es" => $"Hemos abierto un caso de asistencia privado para usted. Puede continuar aquí: <{ticketLink}>",
                "fr" => $"Nous avons ouvert un ticket d’assistance privé pour vous. Poursuivez la conversation ici <{ticketLink}>",
                "sv" => $"Vi har öppnat ett privat supportärende åt dig. Fortsätt här <{ticketLink}>",
                _ => $"We’ve opened a private support ticket for you. Continue here <{ticketLink}>"
            };
            try
            {
                ticket.ConfirmHandoff(await api.SendTicketLinkAsync(sourceChannel, ticket.InteractionId, body, nonce, ct));
            }
            catch (SupportDiscordException ex)
            {
                var retry = ex.Ambiguous ? now.AddSeconds(15)
                    : ex.Retryable && ticket.HandoffAttemptCount < 4 ? now.AddSeconds(30 * (1 << (ticket.HandoffAttemptCount - 1)))
                    : (DateTime?)null;
                ticket.FailHandoff(ex.Code, ex.Ambiguous, retry);
            }
        }

        if (ticket.HandoffState is "sent" or "blocked" or "reconciliation_required")
        {
            var sent = ticket.HandoffState == "sent";
            var summary = sent
                ? (locale == "es" ? "Se publicó el enlace al caso privado en respuesta a la pregunta original en Discord." : locale == "fr" ? "Le lien vers le ticket privé a été publié en réponse à la question initiale sur Discord." : locale == "sv" ? "Länken till det privata supportärendet publicerades som svar på den ursprungliga Discord-frågan."
                    : "The private ticket link was posted as a reply to the original Discord question.")
                : (locale == "es" ? "No se pudo confirmar el enlace al caso privado. Compruebe la pregunta original y los permisos de la aplicación en el canal de Discord." : locale == "fr" ? "Impossible de confirmer le lien vers le ticket privé. Vérifiez la question initiale et les autorisations de l’application dans le salon Discord." : locale == "sv" ? "Länken till supportärendet kunde inte bekräftas. Kontrollera ursprungsfrågan och appens behörigheter i Discord-kanalen."
                    : "The private ticket link could not be confirmed. Check the original question and the app’s Discord channel permissions.");
            await audit.WriteAsync(new(ticket.CompanyId, AuditActorTypes.System, null, "support.discord.ticket_handoff",
                "support_case", ticket.SupportCaseId.ToString("D"), sent ? AuditEventOutcomes.Succeeded : AuditEventOutcomes.Failed,
                summary, ["support", "discord"], Metadata: new Dictionary<string, string?>
                {
                    ["handoffState"] = ticket.HandoffState,
                    ["providerMessageId"] = ticket.HandoffMessageId,
                    ["failureCode"] = ticket.HandoffFailureCode
                }), ct);
        }

        await db.SaveChangesAsync(ct);
    }
}
